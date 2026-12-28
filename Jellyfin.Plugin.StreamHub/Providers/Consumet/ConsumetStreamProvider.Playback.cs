using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

public partial class ConsumetStreamProvider
{
    private static string CleanDirKey(string s)
    {
        var noTag = System.Text.RegularExpressions.Regex.Replace(s, @"\s*\[(?:tvdb|tmdb|imdb)id-[^\]]+\]\s*", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(noTag, @"\s*\(\d{4}\)\s*$", string.Empty).Trim();
    }

    private static string StripStopWords(string s) =>
        string.Join(" ", System.Text.RegularExpressions.Regex.Matches(s.ToLowerInvariant(), "[a-z0-9]+")
            .Select(m => m.Value)
            .Where(w => w is not ("the" or "this" or "a" or "an")));

    private static (Dictionary<string, string> Exact, Dictionary<string, string> Tokens) BuildTvDirectoryIndex(params string[] roots)
    {
        var exact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var keyBase = CleanDirKey(Path.GetFileName(dir));
                    var norm = new string(keyBase.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                    if (!string.IsNullOrEmpty(norm)) exact.TryAdd(norm, dir);
                    var tok = StripStopWords(keyBase);
                    if (tok.Length >= 20) tokens.TryAdd(tok, dir);
                }
            }
            catch (IOException)
            {
                // Ignore transient FUSE/rclone mount errors during directory indexing.
            }
        }
        return (exact, tokens);
    }

    private const int MaxStrmCacheEntries = 512;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime ExpiresUtc, long LastWriteTicks, string Content)> StrmContentCache = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<string?> ReadStrmCachedAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var lastWriteTicks = File.GetLastWriteTimeUtc(path).Ticks;
            var now = DateTime.UtcNow;
            if (StrmContentCache.TryGetValue(path, out var cached) &&
                cached.ExpiresUtc > now &&
                cached.LastWriteTicks == lastWriteTicks)
            {
                return cached.Content;
            }

            var content = (await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)).Trim();
            StrmContentCache[path] = (now.AddMinutes(5), lastWriteTicks, content);
            if (StrmContentCache.Count > MaxStrmCacheEntries)
            {
                foreach (var kv in StrmContentCache)
                {
                    if (kv.Value.ExpiresUtc <= now)
                    {
                        StrmContentCache.TryRemove(kv.Key, out _);
                    }
                }

                if (StrmContentCache.Count > MaxStrmCacheEntries)
                {
                    foreach (var kv in StrmContentCache.OrderBy(x => x.Value.ExpiresUtc).Take(StrmContentCache.Count - MaxStrmCacheEntries))
                    {
                        StrmContentCache.TryRemove(kv.Key, out _);
                    }
                }
            }

            return content;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            StrmContentCache.TryRemove(path, out _);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetMediaSourcesAsync(BaseItem item, CancellationToken cancellationToken)
    {
        if ((item is not Episode && item is not MediaBrowser.Controller.Entities.Movies.Movie) ||
            string.IsNullOrWhiteSpace(item.Path) ||
            !item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var strmUrl = await ReadStrmCachedAsync(item.Path, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(strmUrl) ||
            (!strmUrl.Contains("consumet-proxy", StringComparison.OrdinalIgnoreCase) &&
             !strmUrl.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase) &&
             !strmUrl.Contains("/AnimeKai/ConsumetHls/", StringComparison.OrdinalIgnoreCase)))
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var cfgForOrigin = Plugin.Instance?.Configuration;
        strmUrl = RequestOriginRewriter.RewriteSelfHostedUrl(strmUrl, _httpContextAccessor, cfgForOrigin?.PublicServerUrl);

        var isDonghua = IsChineseDonghua(item);
        var origLangCode = isDonghua ? "zho" : "jpn";
        var origLangTitle = isDonghua ? "Chinese (Original)" : "Japanese (Original)";

        var mediaStreams = new List<MediaStream>
        {
            new()
            {
                Type = MediaStreamType.Video,
                Index = 0,
                Codec = "h264",
                Width = 1920,
                Height = 1080,
                IsDefault = true
            },
            new()
            {
                Type = MediaStreamType.Audio,
                Index = 1,
                Codec = "aac",
                Language = origLangCode,
                Title = origLangTitle,
                IsDefault = true
            }
        };

        var cfg = Plugin.Instance?.Configuration;
        ConsumetWatchResponse? watch = null;
        try
        {
            watch = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(_httpClient, strmUrl, cfg?.ConsumetApiUrl, _logger, cancellationToken, timeoutSeconds: 2.0).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Consumet metadata enrich timed out for {Item}; continuing with fallback MediaSources.", item.Name);
        }
        var hasDub = !string.IsNullOrWhiteSpace(watch?.DubUrl);
        var preferDub = !string.Equals(cfg?.ConsumetPreferredAudio, "sub", StringComparison.OrdinalIgnoreCase);
        var defaultSubs = cfg?.ConsumetEnableSubtitlesByDefault == true;

        var subStreams = new List<MediaStream>();
        if (watch?.Subtitles != null)
        {
            var idx = 2;
            foreach (var sub in watch.Subtitles)
            {
                if (string.IsNullOrWhiteSpace(sub.Url))
                {
                    continue;
                }

                var label = string.IsNullOrWhiteSpace(sub.Lang) ? "English" : sub.Lang.Trim();
                var langCode = ConsumetMetadataEnricher.MapSubtitleLanguage(label);
                subStreams.Add(new MediaStream
                {
                    Type = MediaStreamType.Subtitle,
                    Index = idx++,
                    Codec = "vtt",
                    Language = langCode,
                    Title = label,
                    IsExternal = true,
                    DeliveryMethod = MediaBrowser.Model.Dlna.SubtitleDeliveryMethod.External,
                    DeliveryUrl = $"/AnimeKai/ConsumetSub?url={Uri.EscapeDataString(sub.Url)}",
                    IsDefault = defaultSubs && string.Equals(langCode, "eng", StringComparison.OrdinalIgnoreCase)
                });
            }
        }

        mediaStreams.AddRange(subStreams);
        var defaultRuntimeTicks = watch?.DurationSeconds is > 0
            ? TimeSpan.FromSeconds(watch.DurationSeconds.Value).Ticks
            : item.RunTimeTicks ?? TimeSpan.FromMinutes(item is MediaBrowser.Controller.Entities.Movies.Movie ? 105 : 24).Ticks;
        if (item.RunTimeTicks is null or <= 0)
        {
            item.RunTimeTicks = defaultRuntimeTicks;
        }

        var mkvRouteMatch = System.Text.RegularExpressions.Regex.Match(
            strmUrl,
            @"^(https?://[^/]+)/AnimeKai/Stream/consumet/([^/]+)/([^/?]+)\.mkv",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var hlsRouteMatch = System.Text.RegularExpressions.Regex.Match(
            strmUrl,
            @"^(https?://[^/]+)/AnimeKai/ConsumetHls/([^/]+)/([^/?]+)/master\.m3u8",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        string? BuildHlsUrl(string cat)
        {
            if (mkvRouteMatch.Success)
            {
                return $"{mkvRouteMatch.Groups[1].Value}/AnimeKai/ConsumetHls/{Uri.EscapeDataString(Uri.UnescapeDataString(mkvRouteMatch.Groups[2].Value))}/{Uri.EscapeDataString(Uri.UnescapeDataString(mkvRouteMatch.Groups[3].Value))}/master.m3u8?category={cat}";
            }

            if (hlsRouteMatch.Success)
            {
                return $"{hlsRouteMatch.Groups[1].Value}/AnimeKai/ConsumetHls/{Uri.EscapeDataString(Uri.UnescapeDataString(hlsRouteMatch.Groups[2].Value))}/{Uri.EscapeDataString(Uri.UnescapeDataString(hlsRouteMatch.Groups[3].Value))}/master.m3u8?category={cat}";
            }

            return null;
        }

        var effectiveMkvFallbackUrl = mkvRouteMatch.Success
            ? strmUrl
            : (hlsRouteMatch.Success
                ? $"{hlsRouteMatch.Groups[1].Value}/AnimeKai/Stream/consumet/{Uri.EscapeDataString(Uri.UnescapeDataString(hlsRouteMatch.Groups[2].Value))}/{Uri.EscapeDataString(Uri.UnescapeDataString(hlsRouteMatch.Groups[3].Value))}.mkv"
                : strmUrl);

        MediaSourceInfo MakeSource(string suffix, string name, string path, List<MediaStream> streams, string? containerOverride = null) => new()
        {
            Id = $"{item.Id:N}_consumet_{suffix}",
            Name = name,
            Path = path,
            Protocol = MediaBrowser.Model.MediaInfo.MediaProtocol.Http,
            Container = containerOverride ?? (path.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ? "m3u8" : (path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ? "mkv" : "m3u8")),
            Bitrate = 8000000,
            RunTimeTicks = defaultRuntimeTicks,
            IsRemote = true,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            SupportsProbing = false,
            MediaStreams = streams
        };

        var explicitDub = strmUrl.Contains("category=dub", StringComparison.OrdinalIgnoreCase);
        var explicitSub = strmUrl.Contains("category=sub", StringComparison.OrdinalIgnoreCase);
        var sep = strmUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var sources = new List<MediaSourceInfo>();
        if (explicitDub && hasDub)
        {
            var dubStreams = new List<MediaStream>
            {
                new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1920, Height = 1080, IsDefault = true },
                new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Language = "eng", Title = "English (Dub)", IsDefault = true }
            };
            dubStreams.AddRange(subStreams);
            var dubHls = BuildHlsUrl("dub");
            sources.Add(MakeSource("dub", "English (Dub)", dubHls ?? strmUrl, dubStreams));
            if (dubHls != null)
            {
                var mkvSep = effectiveMkvFallbackUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
                var mkvUrl = effectiveMkvFallbackUrl.Contains("category=", StringComparison.OrdinalIgnoreCase) ? effectiveMkvFallbackUrl : $"{effectiveMkvFallbackUrl}{mkvSep}category=dub";
                sources.Add(MakeSource("dub_mkv", "English (Dub, MKV Remux Fallback)", mkvUrl, dubStreams, "mkv"));
            }
            RegisterNextEpisodeForPrefetch(item, strmUrl, cfg);
            return sources;
        }

        if (explicitSub || explicitDub || !hasDub)
        {
            YouTubeFanDubMatch? ytDub = null;
            if (!hasDub && _youTubeFanDubService != null && cfg?.EnableYouTubeFanDubFallback == true && item is Episode ep)
            {
                ytDub = await _youTubeFanDubService.ResolveEpisodeAsync(ep, watch?.DurationSeconds, cfg, cancellationToken).ConfigureAwait(false);
            }

            var ytBase = !string.IsNullOrWhiteSpace(cfg?.PublicServerUrl)
                ? cfg!.PublicServerUrl.Trim().TrimEnd('/')
                : (string.IsNullOrWhiteSpace(cfg?.YouTubePluginBaseUrl) ? "http://127.0.0.1:8096" : cfg!.YouTubePluginBaseUrl.Trim().TrimEnd('/'));
            var ytSubs = ytDub != null
                ? new List<MediaStream>
                {
                    new()
                    {
                        Type = MediaStreamType.Subtitle, Index = 10, Codec = "vtt", Language = "eng", Title = "English (YouTube)",
                        IsExternal = true, DeliveryMethod = MediaBrowser.Model.Dlna.SubtitleDeliveryMethod.External,
                        DeliveryUrl = $"/api/youtubePlugin/stream/{Uri.EscapeDataString(ytDub.VideoId)}/subtitles/en.vtt",
                        IsDefault = defaultSubs
                    },
                    new()
                    {
                        Type = MediaStreamType.Subtitle, Index = 11, Codec = "vtt", Language = "deu", Title = "Deutsch (YouTube)",
                        IsExternal = true, DeliveryMethod = MediaBrowser.Model.Dlna.SubtitleDeliveryMethod.External,
                        DeliveryUrl = $"/api/youtubePlugin/stream/{Uri.EscapeDataString(ytDub.VideoId)}/subtitles/de.vtt",
                        IsDefault = false
                    }
                }
                : new List<MediaStream>();

            var baseMediaStreams = subStreams.Count == 0 && ytDub is { UseAudioMux: true }
                ? mediaStreams.Concat(ytSubs).ToList()
                : mediaStreams;
            var cleanSubUrl = System.Text.RegularExpressions.Regex.Replace(strmUrl, @"[?&]ytDub=[^&]+", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var cleanMkvUrl = System.Text.RegularExpressions.Regex.Replace(effectiveMkvFallbackUrl, @"[?&]ytDub=[^&]+", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var origCat = explicitDub ? "dub" : "sub";
            var origHls = BuildHlsUrl(origCat);
            var origSource = MakeSource("sub", origLangTitle, origHls ?? cleanSubUrl, baseMediaStreams);
            var origMkvFallback = origHls != null ? MakeSource("sub_mkv", $"{origLangTitle} (MKV Remux Fallback)", cleanMkvUrl, baseMediaStreams, "mkv") : null;

            MediaSourceInfo? ytMuxSource = null;
            MediaSourceInfo? ytStandaloneSource = null;
            if (ytDub != null)
            {
                var muxSubs = subStreams.Count > 0 ? subStreams : ytSubs;
                if (ytDub.UseAudioMux && cleanMkvUrl.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase))
                {
                    var muxStreams = new List<MediaStream>
                    {
                        new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1920, Height = 1080, IsDefault = true },
                        new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Language = "eng", Title = "English (YouTube Fan-Dub)", IsDefault = true },
                        new() { Type = MediaStreamType.Audio, Index = 2, Codec = "aac", Language = origLangCode, Title = origLangTitle, IsDefault = false }
                    }.Concat(muxSubs).ToList();
                    var muxSep = cleanMkvUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
                    var muxPath = cleanMkvUrl.Contains("category=", StringComparison.OrdinalIgnoreCase)
                        ? $"{cleanMkvUrl}{muxSep}ytDub={Uri.EscapeDataString(ytDub.VideoId)}"
                        : $"{cleanMkvUrl}{muxSep}category=sub&ytDub={Uri.EscapeDataString(ytDub.VideoId)}";
                    ytMuxSource = MakeSource("yt_mux", "English (YouTube Fan-Dub, Muxed)", muxPath, muxStreams, "mkv");
                }

                if (!string.Equals(cfg?.YouTubeFanDubMode, "AudioMux", StringComparison.OrdinalIgnoreCase))
                {
                    var ytStreams = new List<MediaStream>
                    {
                        new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 3840, Height = 2160, IsDefault = true },
                        new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Language = "eng", Title = "English (YouTube Fan-Dub)", IsDefault = true }
                    }.Concat(ytSubs).ToList();
                    ytStandaloneSource = new MediaSourceInfo
                    {
                        Id = $"{item.Id:N}_yt_fandub_{ytDub.VideoId}",
                        Name = "English (YouTube 4K Fan-Dub)",
                        Path = $"{ytBase}/api/youtubePlugin/stream/{Uri.EscapeDataString(ytDub.VideoId)}/play",
                        Protocol = MediaBrowser.Model.MediaInfo.MediaProtocol.Http,
                        Container = "hls",
                        Bitrate = 12000000,
                        RunTimeTicks = ytDub.DurationSeconds > 0 ? TimeSpan.FromSeconds(ytDub.DurationSeconds).Ticks : defaultRuntimeTicks,
                        IsRemote = true,
                        SupportsDirectPlay = true,
                        SupportsDirectStream = true,
                        SupportsTranscoding = true,
                        SupportsProbing = false,
                        MediaStreams = ytStreams
                    };
                }
            }

            if (preferDub)
            {
                if (ytStandaloneSource != null) sources.Add(ytStandaloneSource);
                if (ytMuxSource != null) sources.Add(ytMuxSource);
                sources.Add(origSource);
                if (origMkvFallback != null) sources.Add(origMkvFallback);
            }
            else
            {
                sources.Add(origSource);
                if (origMkvFallback != null) sources.Add(origMkvFallback);
                if (ytMuxSource != null) sources.Add(ytMuxSource);
                if (ytStandaloneSource != null) sources.Add(ytStandaloneSource);
            }

            RegisterNextEpisodeForPrefetch(item, cleanSubUrl, cfg);
            return sources;
        }

        var subHls = BuildHlsUrl("sub");
        var dubHls2 = BuildHlsUrl("dub");
        var subSource = MakeSource("sub", "Japanese (Sub)", subHls ?? $"{strmUrl}{sep}category=sub", mediaStreams);
        var dubStreams2 = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1920, Height = 1080, IsDefault = true },
            new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Language = "eng", Title = "English (Dub)", IsDefault = true }
        }.Concat(subStreams).ToList();
        var dubSource = MakeSource("dub", "English (Dub)", dubHls2 ?? $"{strmUrl}{sep}category=dub", dubStreams2);
        sources.Add(preferDub ? dubSource : subSource);
        sources.Add(preferDub ? subSource : dubSource);
        if (dubHls2 != null)
        {
            var mkvSep = effectiveMkvFallbackUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            var mkvUrl = effectiveMkvFallbackUrl.Contains("category=", StringComparison.OrdinalIgnoreCase) ? effectiveMkvFallbackUrl : $"{effectiveMkvFallbackUrl}{mkvSep}category=dub";
            sources.Add(MakeSource("dub_mkv", "English (Dub, MKV Remux Fallback)", mkvUrl, dubStreams2, "mkv"));
        }
        RegisterNextEpisodeForPrefetch(item, strmUrl, cfg);
        return sources;
    }

    private async Task<HttpResponseMessage?> SendWithRetryAsync(string url, int maxAttempts, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            response?.Dispose();
            response = null;
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptCts.CancelAfter(TimeSpan.FromSeconds(30));
                response = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                    _httpClient,
                    url,
                    HttpCompletionOption.ResponseContentRead,
                    attemptCts.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                var code = (int)response.StatusCode;
                var retryable = code == 429 || code >= 500;
                if (!retryable || attempt == maxAttempts - 1)
                {
                    return response;
                }

                var delayMs = response.Headers.RetryAfter?.Delta is { } retryDelta
                    ? (int)Math.Clamp(retryDelta.TotalMilliseconds, 500, 15000)
                    : (int)(1000 * Math.Pow(2, attempt));
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                response?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Consumet HTTP request failed for {Url} (attempt {Attempt}/{Max})", LogSanitizer.Sanitize(url), attempt + 1, maxAttempts);
                if (attempt == maxAttempts - 1)
                {
                    return null;
                }

                await Task.Delay((int)(1000 * Math.Pow(2, attempt)), cancellationToken).ConfigureAwait(false);
            }
        }

        return response;
    }

}
