using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Shared helper for atomic, LRU-cached, seekable MKV remuxing via jellyfin-ffmpeg.
/// </summary>
internal static class MkvRemuxHelper
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RemuxLocks = new();
    private static readonly ConcurrentDictionary<string, DateTime> RecentLiveStreams = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)> InputCache = new();
    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders = new Dictionary<string, string>();

    internal static void MarkLiveStreamed(string provider, string episodeId, string category)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var now = DateTime.UtcNow;
        RecentLiveStreams[$"{provider}|{episodeId}|{cat}"] = now;
        RecentLiveStreams[$"{provider}|{episodeId}"] = now;
    }

    internal static bool WasLiveStreamedRecently(string? mediaPath, string? itemPath)
    {
        var now = DateTime.UtcNow;
        foreach (var kvp in RecentLiveStreams)
        {
            if (now - kvp.Value > TimeSpan.FromHours(3))
            {
                RecentLiveStreams.TryRemove(kvp.Key, out _);
            }
        }

        var text = $"{mediaPath} {itemPath}";
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var kvp in RecentLiveStreams)
        {
            var parts = kvp.Key.Split('|');
            if (parts.Length >= 2 &&
                text.Contains(parts[0], StringComparison.OrdinalIgnoreCase) &&
                text.Contains(parts[1], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string GetConsumetCachePath(string provider, string episodeId, string category = "sub", string? ytDubId = null)
    {
        const string cacheDir = "/tmp/animekai-consumet-cache";
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var suffix = cat == "dub" ? "_dub" : string.Empty;
        var ytSuffix = !string.IsNullOrWhiteSpace(ytDubId) ? $"_yt_{ytDubId}" : string.Empty;
        var safeKey = $"{provider}_{episodeId}{suffix}{ytSuffix}".Replace('/', '_').Replace('\\', '_').Replace(' ', '_');
        return Path.Combine(cacheDir, $"{safeKey}.mkv");
    }

    private static readonly ConcurrentDictionary<string, DateTime> DirectHostNegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTime> DirectSourceNegativeCache = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsDirectHostBlocked(string? host) =>
        !string.IsNullOrWhiteSpace(host) &&
        DirectHostNegativeCache.TryGetValue(host, out var until) &&
        DateTime.UtcNow < until;

    private static TimeSpan GetDefaultNegativeCacheTtl() =>
        TimeSpan.FromMinutes(Math.Clamp(Plugin.Instance?.Configuration?.DirectHostNegativeCacheMinutes ?? 15, 1, 120));

    internal static void MarkDirectHostBlocked(string? host, TimeSpan? ttl = null)
    {
        if (!string.IsNullOrWhiteSpace(host))
        {
            DirectHostNegativeCache[host] = DateTime.UtcNow.Add(ttl ?? GetDefaultNegativeCacheTtl());
        }
    }

    internal static bool IsDirectSourceBlocked(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) &&
        DirectSourceNegativeCache.TryGetValue(sourceId, out var until) &&
        DateTime.UtcNow < until;

    internal static void MarkDirectSourceBlocked(string? sourceId, TimeSpan? ttl = null)
    {
        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            DirectSourceNegativeCache[sourceId] = DateTime.UtcNow.Add(ttl ?? GetDefaultNegativeCacheTtl());
        }
    }

    private static readonly string[] AllowedDirectProxySuffixes = { ".dramahot.top", ".drama1.cfd", ".zokoanime.video", ".nexabloom.top", "dramahot.top", "drama1.cfd", "zokoanime.video", "nexabloom.top" };

    internal static string BuildLoopbackDirectProxyUrl(string upstreamUrl, IReadOnlyDictionary<string, string>? headers)
    {
        var refHdr = headers is not null && headers.TryGetValue("Referer", out var rv) && !string.IsNullOrWhiteSpace(rv)
            ? rv
            : "https://zokoanime.video/";
        return $"http://127.0.0.1:8096/AnimeKai/DirectProxy/playlist.m3u8?u={Uri.EscapeDataString(upstreamUrl)}&ref={Uri.EscapeDataString(refHdr)}";
    }

    internal static bool IsAllowedDirectProxyHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var h = host.Trim().ToLowerInvariant();
        foreach (var suffix in AllowedDirectProxySuffixes)
        {
            if (suffix.StartsWith('.') ? h.EndsWith(suffix, StringComparison.Ordinal) : h == suffix)
            {
                return true;
            }
        }

        return false;
    }

    internal static string RewriteDirectHlsPlaylist(string playlist, string baseUrl, string referer)
    {
        if (string.IsNullOrEmpty(playlist) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
        {
            return playlist;
        }

        var encRef = Uri.EscapeDataString(referer);
        var lines = playlist.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var hasCr = lines[i].EndsWith('\r');
            var raw = hasCr ? lines[i][..^1] : lines[i];
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (trimmed.StartsWith('#'))
            {
                // Rewrite URI="..." attributes inside #EXT-X-MEDIA / #EXT-X-KEY / #EXT-X-MAP tags.
                var updated = System.Text.RegularExpressions.Regex.Replace(
                    raw,
                    @"URI=""([^""]+)""",
                    m =>
                    {
                        var abs = Uri.TryCreate(baseUri, m.Groups[1].Value, out var u) ? u.ToString() : m.Groups[1].Value;
                        var isList = abs.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
                        var name = isList ? "playlist.m3u8" : "segment.ts";
                        return $"URI=\"/AnimeKai/DirectProxy/{name}?u={Uri.EscapeDataString(abs)}&ref={encRef}\"";
                    },
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                lines[i] = hasCr ? updated + "\r" : updated;
                continue;
            }

            var targetAbs = Uri.TryCreate(baseUri, trimmed, out var resolved) ? resolved.ToString() : trimmed;
            var segName = targetAbs.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ? "playlist.m3u8" : "segment.ts";
            var proxied = $"/AnimeKai/DirectProxy/{segName}?u={Uri.EscapeDataString(targetAbs)}&ref={encRef}";
            lines[i] = hasCr ? proxied + "\r" : proxied;
        }

        return string.Join('\n', lines);
    }

    internal static void ApplyProxyEnvironment(ProcessStartInfo psi, string? proxyUrl)
    {
        if (string.IsNullOrWhiteSpace(proxyUrl))
        {
            return;
        }

        var p = proxyUrl.Trim();
        psi.Environment["http_proxy"] = p;
        psi.Environment["https_proxy"] = p;
        psi.Environment["HTTP_PROXY"] = p;
        psi.Environment["HTTPS_PROXY"] = p;
        psi.Environment["no_proxy"] = "127.0.0.1,localhost,consumet-proxy,jellyseerr,omniroute";
    }

    internal static void ClearDirectHostNegativeCache()
    {
        DirectHostNegativeCache.Clear();
        DirectSourceNegativeCache.Clear();
    }

    internal static string RewriteConsumetHlsPlaylist(
        string playlist,
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string? preferredCategory = null,
        bool preferGerman = true,
        bool hasEnglishSubtitle = false)
    {
        if (string.IsNullOrEmpty(playlist))
        {
            return playlist;
        }

        var normalizedBase = consumetBaseUrl.TrimEnd('/');
        var proxyPrefix = $"/AnimeKai/ConsumetHls/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(episodeId)}/";
        var rewritten = playlist.Replace($"{normalizedBase}/anime/{provider}/stream/{episodeId}/", proxyPrefix, StringComparison.OrdinalIgnoreCase);
        rewritten = rewritten.Replace($"http://127.0.0.1:3000/anime/{provider}/stream/{episodeId}/", proxyPrefix, StringComparison.OrdinalIgnoreCase);
        rewritten = rewritten.Replace($"http://consumet-proxy:3000/anime/{provider}/stream/{episodeId}/", proxyPrefix, StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(preferredCategory) && !hasEnglishSubtitle)
        {
            return rewritten;
        }

        var lineList = rewritten.Split('\n').ToList();
        if (!string.IsNullOrWhiteSpace(preferredCategory))
        {
            var audioIndices = new List<(int Index, string Lang)>();
            for (var i = 0; i < lineList.Count; i++)
            {
                var trimmed = lineList[i].Trim();
                if (!trimmed.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var lm = System.Text.RegularExpressions.Regex.Match(trimmed, @"LANGUAGE=""([^""]+)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var lang = lm.Success ? lm.Groups[1].Value.Trim().ToLowerInvariant() : string.Empty;
                audioIndices.Add((i, lang));
            }

            if (audioIndices.Count > 1)
            {
                var isDub = string.Equals(preferredCategory, "dub", StringComparison.OrdinalIgnoreCase);
                var priorities = isDub
                    ? (preferGerman ? new[] { "de", "deu", "ger", "en", "eng", "ja", "jpn" } : new[] { "en", "eng", "ja", "jpn" })
                    : new[] { "ja", "jpn", "en", "eng" };

                int selectedLine = -1;
                foreach (var target in priorities)
                {
                    var match = audioIndices.FirstOrDefault(a => string.Equals(a.Lang, target, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrEmpty(match.Lang))
                    {
                        selectedLine = match.Index;
                        break;
                    }
                }

                if (selectedLine >= 0)
                {
                    foreach (var (idx, _) in audioIndices)
                    {
                        var flag = idx == selectedLine ? "YES" : "NO";
                        var hasCr = lineList[idx].EndsWith('\r');
                        var clean = hasCr ? lineList[idx][..^1] : lineList[idx];
                        clean = System.Text.RegularExpressions.Regex.Replace(clean, @"DEFAULT=(?:YES|NO)", $"DEFAULT={flag}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        clean = System.Text.RegularExpressions.Regex.Replace(clean, @"AUTOSELECT=(?:YES|NO)", $"AUTOSELECT={flag}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        lineList[idx] = hasCr ? clean + "\r" : clean;
                    }

                    // Place the selected DEFAULT=YES audio track first so players that pick index 0 or ignore DEFAULT=YES choose the right language.
                    var firstAudioIdx = audioIndices[0].Index;
                    if (selectedLine != firstAudioIdx)
                    {
                        var preferredLine = lineList[selectedLine];
                        lineList.RemoveAt(selectedLine);
                        lineList.Insert(firstAudioIdx, preferredLine);
                    }
                }
            }
        }

        if (hasEnglishSubtitle && !rewritten.Contains("TYPE=SUBTITLES", StringComparison.OrdinalIgnoreCase))
        {
            return InjectEnglishSubtitle(string.Join('\n', lineList), provider, episodeId);
        }

        return string.Join('\n', lineList);
    }

    internal static string InjectEnglishSubtitle(string playlist, string provider, string episodeId)
    {
        if (string.IsNullOrEmpty(playlist) || playlist.Contains("TYPE=SUBTITLES", StringComparison.OrdinalIgnoreCase))
        {
            return playlist;
        }

        var proxyPrefix = $"/AnimeKai/ConsumetHls/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(episodeId)}/";
        var lineList = playlist.Split('\n').ToList();
        var insertAt = lineList.FindIndex(l => l.TrimStart().StartsWith("#EXT-X-VERSION", StringComparison.OrdinalIgnoreCase));
        if (insertAt < 0)
        {
            insertAt = lineList.FindIndex(l => l.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase));
        }

        if (insertAt >= 0)
        {
            // RFC 8216 §4.3.4.1: TYPE=SUBTITLES URI MUST point to an HLS media playlist (.m3u8), never a raw .vtt file.
            var subTag = $"#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subs\",NAME=\"English\",DEFAULT=NO,AUTOSELECT=YES,LANGUAGE=\"en\",URI=\"{proxyPrefix}sub_0.m3u8?category=sub\"";
            lineList.Insert(insertAt + 1, subTag);
            for (var i = insertAt + 2; i < lineList.Count; i++)
            {
                var hasCr = lineList[i].EndsWith('\r');
                var clean = hasCr ? lineList[i][..^1] : lineList[i];
                if (clean.TrimStart().StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase) &&
                    !clean.Contains("SUBTITLES=", StringComparison.OrdinalIgnoreCase))
                {
                    clean += ",SUBTITLES=\"subs\"";
                    lineList[i] = hasCr ? clean + "\r" : clean;
                }
            }
        }

        return string.Join('\n', lineList);
    }

    internal static string BuildSubtitleMediaPlaylist(string provider, string episodeId, string subAsset = "sub_0.vtt")
    {
        var proxyPrefix = $"/AnimeKai/ConsumetHls/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(episodeId)}/";
        return "#EXTM3U\n"
            + "#EXT-X-VERSION:3\n"
            + "#EXT-X-TARGETDURATION:7200\n"
            + "#EXT-X-PLAYLIST-TYPE:VOD\n"
            + "#EXTINF:7200.0,\n"
            + $"{proxyPrefix}{subAsset}?category=sub\n"
            + "#EXT-X-ENDLIST\n";
    }

    internal static async Task StreamConsumetLiveMkvAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        Stream outputStream,
        ILogger logger,
        CancellationToken cancellationToken,
        string? ytDubAudioUrl = null,
        Action? onLiveStarted = null,
        ConsumetDynamicDirectResolver? dynamicResolver = null)
    {
        var preferredCat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var sourceCat = preferredCat;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var resolved = await ResolveFfmpegInputsAsync(consumetBaseUrl, provider, episodeId, sourceCat, cancellationToken, dynamicResolver, logger).ConfigureAwait(false);
            if (resolved == null)
            {
                return;
            }

            var (streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, audioTracks, effectiveCat, headers, proxyUrl) = resolved.Value;
            var isYtDub = !string.IsNullOrWhiteSpace(ytDubAudioUrl);
            var finalAltAudio = isYtDub ? ytDubAudioUrl : altAudioUrl;
            var targetAudioPref = audioTracks.Count > 1 ? preferredCat : effectiveCat;
            // Sparse subtitle streams make ffprobe (Jellyfin's analyzeduration 200M) wait for the full window on a live pipe,
            // causing endless loading; subtitles are muxed only into the cached file.
            var psi = BuildFfmpegProcessStartInfo(streamUrl, finalAltAudio, targetAudioPref, new List<ConsumetSubtitle>(), bestVideoIdx, audioTracks, "pipe:1", isPipe: true, isYtDub: isYtDub, headers: headers, proxyUrl: proxyUrl);
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return;
            }

            var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                var headBuf = new byte[8192];
                var headRead = 0;
                var headTimedOut = false;
                using var headCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headCts.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    while (headRead < headBuf.Length)
                    {
                        var n = await proc.StandardOutput.BaseStream.ReadAsync(headBuf.AsMemory(headRead, headBuf.Length - headRead), headCts.Token).ConfigureAwait(false);
                        if (n == 0)
                        {
                            break;
                        }

                        headRead += n;
                        if (headRead >= 1024)
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    headTimedOut = true;
                }

                if (headTimedOut || headRead == 0)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
                    var errTail = string.Empty;
                    try
                    {
                        var errText = await stderrTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(errText))
                        {
                            errTail = errText.Trim().Replace('\n', ' ').Replace('\r', ' ');
                            if (errTail.Length > 360) errTail = errTail[^360..];
                        }
                    }
                    catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
                    {
                        // stderr drain is best-effort only
                    }

                    logger.LogWarning("Consumet live MKV produced no data ({Reason}) for {Provider}/{Ep} source={Src}; {Next}{Err}", headTimedOut ? "timeout" : "exit", provider, episodeId, sourceCat, sourceCat == "dub" ? "falling back to sub" : "retrying", string.IsNullOrEmpty(errTail) ? string.Empty : $" | stderr={errTail}");
                    InputCache.TryRemove($"{provider}_{episodeId}_{sourceCat}", out _);
                    dynamicResolver?.Invalidate(provider, episodeId, sourceCat);
                    if (sourceCat == "dub")
                    {
                        sourceCat = "sub";
                        continue;
                    }

                    if (attempt == 0)
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return;
                }

                MarkLiveStreamed(provider, episodeId, preferredCat);
                onLiveStarted?.Invoke();
                await outputStream.WriteAsync(headBuf.AsMemory(0, headRead), cancellationToken).ConfigureAwait(false);
                await proc.StandardOutput.BaseStream.CopyToAsync(outputStream, 65536, cancellationToken).ConfigureAwait(false);
                await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (proc.ExitCode != 0)
                {
                    var err = await stderrTask.ConfigureAwait(false);
                    logger.LogWarning("Consumet live MKV stream exited with {Code} for {Provider}/{Ep}: {Err}", proc.ExitCode, provider, episodeId, err);
                }

                return;
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* already exited */ }
                throw;
            }
            catch (IOException)
            {
                return;
            }
            finally
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
            }
        }
    }

    internal static Task<string?> EnsureConsumetMkvAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        ILogger logger,
        CancellationToken cancellationToken) =>
        EnsureConsumetMkvAsync(consumetBaseUrl, provider, episodeId, "sub", logger, cancellationToken);

    private static readonly ConcurrentDictionary<string, DateTime> ConsumetNegativeCache = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsInConsumetNegativeCache(string provider, string episodeId, string category)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        return ConsumetNegativeCache.TryGetValue($"{provider}:{episodeId}:{cat}", out var until) && DateTime.UtcNow < until;
    }

    internal static void MarkConsumetFailure(string provider, string episodeId, string category)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        ConsumetNegativeCache[$"{provider}:{episodeId}:{cat}"] = DateTime.UtcNow.AddMinutes(5);
    }

    internal static void ClearConsumetNegativeCache() => ConsumetNegativeCache.Clear();

    internal static async Task<string?> EnsureConsumetMkvAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        ILogger logger,
        CancellationToken cancellationToken,
        string? ytDubId = null,
        string? ytDubAudioUrl = null,
        ConsumetDynamicDirectResolver? dynamicResolver = null,
        bool isPrefetch = false)
    {
        const string cacheDir = "/tmp/animekai-consumet-cache";
        const int maxFiles = MkvDualAudioHelper.DefaultMaxCacheFiles;
        const long maxBytes = MkvDualAudioHelper.DefaultMaxCacheBytes;
        Directory.CreateDirectory(cacheDir);

        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var suffix = cat == "dub" ? "_dub" : string.Empty;
        var ytSuffix = !string.IsNullOrWhiteSpace(ytDubId) ? $"_yt_{ytDubId}" : string.Empty;
        var safeKey = $"{provider}_{episodeId}{suffix}{ytSuffix}".Replace('/', '_').Replace('\\', '_').Replace(' ', '_');
        var cachePath = Path.Combine(cacheDir, $"{safeKey}.mkv");
        if (File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, null, logger, cancellationToken).ConfigureAwait(false))
            {
                MkvDualAudioHelper.Touch(cachePath);
                return cachePath;
            }

            try { File.Delete(cachePath); } catch (IOException) { /* busy */ }
        }

        if (IsInConsumetNegativeCache(provider, episodeId, cat) && dynamicResolver is null)
        {
            logger.LogDebug("ConsumetNegativeCache hit for {Provider}/{Ep} ({Cat}); failing fast.", provider, episodeId, cat);
            return null;
        }

        var globalGate = MkvDualAudioHelper.GlobalActiveRemuxGate;
        if (isPrefetch)
        {
            if (!await globalGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                logger.LogDebug("Skipping prefetch for {Provider}/{Ep} ({Cat}): active remux already running.", provider, episodeId, cat);
                return null;
            }
        }
        else
        {
            await globalGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();

        var gate = RemuxLocks.GetOrAdd($"c_{safeKey}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var partPath = $"{cachePath}.part";
        try
        {
            if (File.Exists(cachePath))
            {
                if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, null, logger, cancellationToken).ConfigureAwait(false))
                {
                    MkvDualAudioHelper.Touch(cachePath);
                    return cachePath;
                }

                try { File.Delete(cachePath); } catch (IOException) { /* busy */ }
            }

            MkvDualAudioHelper.PruneCache(cacheDir, maxFiles, maxBytes);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var resolveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                resolveCts.CancelAfter(TimeSpan.FromSeconds(15));
                (string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)? resolved;
                try
                {
                    resolved = await ResolveFfmpegInputsAsync(consumetBaseUrl, provider, episodeId, cat, resolveCts.Token, dynamicResolver, logger).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("ResolveFfmpegInputs timed out after 15s for {Provider}/{Ep} ({Cat}, attempt {Attempt}).", provider, episodeId, cat, attempt + 1);
                    if (attempt == 0) continue;
                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                if (resolved == null)
                {
                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                var (streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, audioTracks, effectiveCat, headers, proxyUrl) = resolved.Value;
                var isYtDub = !string.IsNullOrWhiteSpace(ytDubAudioUrl);
                var finalAltAudio = isYtDub ? ytDubAudioUrl : altAudioUrl;
                var targetAudioPref = audioTracks.Count > 1 ? cat : effectiveCat;
                var psi = BuildFfmpegProcessStartInfo(streamUrl, finalAltAudio, targetAudioPref, subs, bestVideoIdx, audioTracks, partPath, isYtDub: isYtDub, headers: headers, proxyUrl: proxyUrl);

                using var proc = Process.Start(psi);
                if (proc == null)
                {
                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);

                var validMkv = proc.ExitCode == 0 && File.Exists(partPath) &&
                    await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(partPath, durationSeconds, logger, cancellationToken).ConfigureAwait(false);

                if (!validMkv)
                {
                    logger.LogWarning("Consumet MKV remux incomplete/failed ({ExitCode}, attempt {Attempt}) for {Provider}/{Ep}: {Err}", proc.ExitCode, attempt + 1, provider, episodeId, stderr);
                    if (File.Exists(partPath))
                    {
                        try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                    }

                    InputCache.TryRemove($"{provider}_{episodeId}_{cat}", out _);
                    if (attempt == 0)
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                ConsumetNegativeCache.TryRemove($"{provider}:{episodeId}:{cat}", out _);
                File.Move(partPath, cachePath, overwrite: true);
                MkvDualAudioHelper.Touch(cachePath);
                var sizeMb = new FileInfo(cachePath).Length / (1024.0 * 1024.0);
                logger.LogInformation("Cached Consumet MKV {Provider}/{Ep} ({Cat}, prefetch={Prefetch}, size={SizeMb:F1}MB, elapsed={ElapsedMs}ms)", provider, episodeId, cat, isPrefetch, sizeMb, sw.ElapsedMilliseconds);
                return cachePath;
            }

            MarkConsumetFailure(provider, episodeId, cat);
            return null;
        }
        catch
        {
            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch (IOException) { /* busy */ }
            }

            throw;
        }
        finally
        {
            gate.Release();
            globalGate.Release();
        }
    }

    private static async Task<(string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)?> ResolveFfmpegInputsAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        CancellationToken cancellationToken,
        ConsumetDynamicDirectResolver? dynamicResolver = null,
        ILogger? logger = null)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var cacheKey = $"{provider}_{episodeId}_{cat}";
        if (InputCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return (cached.StreamUrl, cached.AltAudioUrl, cached.DurationSeconds, cached.Subs, cached.BestVideoIdx, cached.AudioTracks, cached.EffectiveCat, cached.Headers, cached.ProxyUrl);
        }

        var gate = RemuxLocks.GetOrAdd($"i_{cacheKey}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (InputCache.TryGetValue(cacheKey, out cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                return (cached.StreamUrl, cached.AltAudioUrl, cached.DurationSeconds, cached.Subs, cached.BestVideoIdx, cached.AudioTracks, cached.EffectiveCat, cached.Headers, cached.ProxyUrl);
            }

            (string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)? directFallback = null;
            if (dynamicResolver is not null)
            {
                var direct = await TryResolveDynamicDirectAsync(dynamicResolver, provider, episodeId, cat, cancellationToken, logger).ConfigureAwait(false);
                if (direct is not null && (direct.Value.AudioTracks.Count > 1 || !string.IsNullOrWhiteSpace(direct.Value.AltAudioUrl)))
                {
                    InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), direct.Value.StreamUrl, direct.Value.AltAudioUrl, direct.Value.DurationSeconds, direct.Value.Subs, direct.Value.BestVideoIdx, direct.Value.AudioTracks, direct.Value.EffectiveCat, direct.Value.Headers, direct.Value.ProxyUrl);
                    return direct;
                }

                // Keep single-audio untagged direct stream only as fallback so consumet-proxy can supply multi-audio + language metadata + subtitles.
                directFallback = direct;
            }

            var baseUrl = consumetBaseUrl.TrimEnd('/');
            var watchUrl = $"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/watch/{Uri.EscapeDataString(episodeId)}?category={cat}";

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            string? json = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var resp = await http.GetAsync(watchUrl, cancellationToken).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    }

                    if ((int)resp.StatusCode != 429 && (int)resp.StatusCode < 500)
                    {
                        if (directFallback is not null)
                        {
                            InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), directFallback.Value.StreamUrl, directFallback.Value.AltAudioUrl, directFallback.Value.DurationSeconds, directFallback.Value.Subs, directFallback.Value.BestVideoIdx, directFallback.Value.AudioTracks, directFallback.Value.EffectiveCat, directFallback.Value.Headers, directFallback.Value.ProxyUrl);
                            return directFallback;
                        }

                        return null;
                    }
                }
                catch (HttpRequestException) when (attempt == 0)
                {
                    // Retry once after brief backoff
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            var watch = JsonSerializer.Deserialize<ConsumetWatchResponse>(json);
            var streamUrl = watch?.Sources?.FirstOrDefault(s => s.IsM3U8)?.Url ?? watch?.Sources?.FirstOrDefault()?.Url;
            if (string.IsNullOrWhiteSpace(streamUrl))
            {
                return null;
            }

            var durationSeconds = watch?.DurationSeconds;
            var candidateSubs = (watch?.Subtitles ?? new List<ConsumetSubtitle>())
                .Where(s => !string.IsNullOrWhiteSpace(s.Url))
                .OrderBy(s =>
                {
                    var lang = (s.Lang ?? string.Empty).ToLowerInvariant();
                    if (lang.Contains("german", StringComparison.Ordinal) || lang.Contains("deutsch", StringComparison.Ordinal)) return 0;
                    if (lang.Contains("english", StringComparison.Ordinal)) return 1;
                    if (lang.Contains("japanese", StringComparison.Ordinal)) return 2;
                    return 3;
                })
                .Take(8)
                .ToList();
            var subs = await MkvDualAudioHelper.VerifySubtitlesParallelAsync(http, candidateSubs, cancellationToken).ConfigureAwait(false);
            var effectiveCat = string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(watch?.DubUrl) ? "sub" : cat;
            var (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, streamUrl, cancellationToken).ConfigureAwait(false);
            string? altAudioUrl = null;
            if (audioTracks.Count <= 1 && (string.Equals(effectiveCat, cat, StringComparison.OrdinalIgnoreCase) || subs.Count == 0))
            {
                var (resolvedAltUrl, extraSubs) = await MkvDualAudioHelper.ResolveAltAudioAsync(http, baseUrl, provider, episodeId, effectiveCat, cancellationToken).ConfigureAwait(false);
                altAudioUrl = string.Equals(effectiveCat, cat, StringComparison.OrdinalIgnoreCase) ? resolvedAltUrl : null;
                if (subs.Count == 0 && extraSubs.Count > 0)
                {
                    var verifiedExtra = await MkvDualAudioHelper.VerifySubtitlesParallelAsync(http, extraSubs.Take(8).ToList(), cancellationToken).ConfigureAwait(false);
                    subs.AddRange(verifiedExtra);
                }
            }

            // Pre-flight check first video + audio HLS segments so a 429/502 CDN does not stall ffmpeg for 100s+
            if (!await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, streamUrl, cancellationToken).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(altAudioUrl) && string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase))
                {
                    var (subUrl, extraSubs) = await MkvDualAudioHelper.ResolveAltAudioAsync(http, baseUrl, provider, episodeId, "dub", cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(subUrl))
                    {
                        altAudioUrl = subUrl;
                        if (subs.Count == 0 && extraSubs.Count > 0)
                        {
                            subs.AddRange(await MkvDualAudioHelper.VerifySubtitlesParallelAsync(http, extraSubs.Take(8).ToList(), cancellationToken).ConfigureAwait(false));
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(altAudioUrl) &&
                    await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, altAudioUrl, cancellationToken).ConfigureAwait(false))
                {
                    streamUrl = altAudioUrl;
                    altAudioUrl = null;
                    effectiveCat = string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase) ? "sub" : effectiveCat;
                    (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, streamUrl, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(altAudioUrl) &&
                     !await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, altAudioUrl, cancellationToken).ConfigureAwait(false))
            {
                altAudioUrl = null;
            }

            // Prevent cross-muxing mismatched video/audio (e.g. Crunchyroll intro bumper present only in dub).
            if (!string.IsNullOrWhiteSpace(altAudioUrl))
            {
                var primaryDurTask = DirectMkvCacheHelper.ProbeDurationSecondsAsync(streamUrl, string.Empty, null, cancellationToken);
                var altDurTask = DirectMkvCacheHelper.ProbeDurationSecondsAsync(altAudioUrl, string.Empty, null, cancellationToken);
                await Task.WhenAll(primaryDurTask, altDurTask).ConfigureAwait(false);
                var sync = DirectMkvCacheHelper.EvaluateDualAudioSync(
                    subDurationSec: string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase) ? altDurTask.Result : primaryDurTask.Result,
                    dubDurationSec: string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase) ? primaryDurTask.Result : altDurTask.Result,
                    preferEng: string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase));

                if (!sync.IncludeAltAudio)
                {
                    if (string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase))
                    {
                        streamUrl = altAudioUrl;
                        altAudioUrl = null;
                        effectiveCat = "dub";
                        subs.Clear();
                        (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, streamUrl, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        altAudioUrl = null;
                    }
                }
            }

            InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, audioTracks, effectiveCat, EmptyHeaders, null);
            if (string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase) && !string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase))
            {
                InputCache[$"{provider}_{episodeId}_sub"] = InputCache[cacheKey];
            }

            return (streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, audioTracks, effectiveCat, EmptyHeaders, null);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<(string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)?> TryResolveDynamicDirectAsync(
        ConsumetDynamicDirectResolver dynamicResolver,
        string provider,
        string episodeId,
        string category,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var direct = await dynamicResolver.TryResolveAsync(provider, episodeId, category, cancellationToken).ConfigureAwait(false);
        if (direct is null)
        {
            return null;
        }

        var primaryUrl = direct.Primary.Url.ToString();
        var primaryHost = direct.Primary.Url.Host;
        var vpnProxyUrl = Plugin.Instance?.Configuration?.VpnProxyUrl;
        string? effectiveProxy = !string.IsNullOrWhiteSpace(vpnProxyUrl) && IsAllowedDirectProxyHost(primaryHost)
            ? vpnProxyUrl.Trim()
            : null;
        if (effectiveProxy is null && IsDirectHostBlocked(primaryHost))
        {
            logger?.LogDebug("Skipping direct source {Source} host {Host} (negative-cached) for {Provider}/{Ep}", direct.SourceId, primaryHost, provider, episodeId);
            return null;
        }

        using var http = CreateHttpClient(direct.Primary.Headers, effectiveProxy);
        if (!await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, primaryUrl, cancellationToken).ConfigureAwait(false))
        {
            // Retry via VpnProxyUrl once if we didn't already use it.
            if (effectiveProxy is null && !string.IsNullOrWhiteSpace(vpnProxyUrl))
            {
                effectiveProxy = vpnProxyUrl.Trim();
                using var proxyHttp = CreateHttpClient(direct.Primary.Headers, effectiveProxy);
                if (await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(proxyHttp, primaryUrl, cancellationToken).ConfigureAwait(false))
                {
                    var (pVideoIdx, pAudio) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(proxyHttp, primaryUrl, cancellationToken).ConfigureAwait(false);
                    var pSubs = (direct.Primary.Subtitles ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Url.ToString())).Take(8)
                        .Select(s => new ConsumetSubtitle { Url = s.Url.ToString(), Lang = string.IsNullOrWhiteSpace(s.Label) ? s.Language : s.Label }).ToList();
                    var pUseLoopback = IsAllowedDirectProxyHost(primaryHost);
                    var pFfmpegPrimary = pUseLoopback ? BuildLoopbackDirectProxyUrl(primaryUrl, direct.Primary.Headers) : primaryUrl;
                    return (pFfmpegPrimary, null, null, pSubs, pVideoIdx, pAudio, category, pUseLoopback ? EmptyHeaders : direct.Primary.Headers, pUseLoopback ? null : effectiveProxy);
                }
            }

            MarkDirectHostBlocked(primaryHost);
            MarkDirectSourceBlocked(direct.SourceId);
            logger?.LogInformation("Direct source {Source} host {Host} failed health probe (proxy={Proxy}) for {Provider}/{Ep}; negative-caching host/source for 15m and falling back to Consumet.", direct.SourceId, primaryHost, effectiveProxy ?? "none", provider, episodeId);
            return null;
        }

        var (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, primaryUrl, cancellationToken).ConfigureAwait(false);
        string? altUrl = direct.Alternate?.Url.ToString();
        if (!string.IsNullOrWhiteSpace(altUrl) &&
            !await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, altUrl, cancellationToken).ConfigureAwait(false))
        {
            altUrl = null;
        }

        var subs = (direct.Primary.Subtitles ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s.Url.ToString()))
            .Take(8)
            .Select(s => new ConsumetSubtitle { Url = s.Url.ToString(), Lang = string.IsNullOrWhiteSpace(s.Label) ? s.Language : s.Label })
            .ToList();
        // Route ffmpeg through loopback DirectProxy for CDNs that mask MPEG-TS segments as .ts.jpg
        // because ffmpeg 8.1 rejects extension mismatches even with -allowed_segment_extensions ALL.
        var useLoopback = IsAllowedDirectProxyHost(primaryHost);
        var ffmpegPrimary = useLoopback ? BuildLoopbackDirectProxyUrl(primaryUrl, direct.Primary.Headers) : primaryUrl;
        var ffmpegAlt = !string.IsNullOrWhiteSpace(altUrl) && direct.Alternate is not null && IsAllowedDirectProxyHost(direct.Alternate.Url.Host)
            ? BuildLoopbackDirectProxyUrl(altUrl, direct.Alternate.Headers)
            : altUrl;
        return (ffmpegPrimary, ffmpegAlt, null, subs, bestVideoIdx, audioTracks, category, useLoopback ? EmptyHeaders : direct.Primary.Headers, useLoopback ? null : effectiveProxy);
    }

    internal static HttpClient CreateHttpClient(IReadOnlyDictionary<string, string>? headers, string? proxyUrl = null)
    {
        HttpMessageHandler handler = string.IsNullOrWhiteSpace(proxyUrl)
            ? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }
            : new HttpClientHandler
            {
                Proxy = new System.Net.WebProxy(proxyUrl.Trim()),
                UseProxy = true
            };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        var hasCustomUa = headers is not null && headers.Keys.Any(k => string.Equals(k, "User-Agent", StringComparison.OrdinalIgnoreCase));
        if (!hasCustomUa)
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        }

        if (headers is not null)
        {
            foreach (var pair in headers)
            {
                http.DefaultRequestHeaders.TryAddWithoutValidation(pair.Key, pair.Value);
            }
        }

        return http;
    }

    internal static ProcessStartInfo BuildFfmpegProcessStartInfo(
        string streamUrl,
        string? altAudioUrl,
        string category,
        IReadOnlyList<ConsumetSubtitle> subs,
        int bestVideoIdx,
        IReadOnlyList<(string LangCode, string Title)> audioTracks,
        string outputTarget,
        bool isPipe = false,
        bool isYtDub = false,
        IReadOnlyDictionary<string, string>? headers = null,
        string? proxyUrl = null)
    {
        var ffmpegPath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg") ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : "ffmpeg";
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ApplyProxyEnvironment(psi, proxyUrl);

        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-fflags");
        psi.ArgumentList.Add("+genpts");
        psi.ArgumentList.Add("-avoid_negative_ts");
        psi.ArgumentList.Add("make_zero");
        psi.ArgumentList.Add("-start_at_zero");
        psi.ArgumentList.Add("-analyzeduration");
        psi.ArgumentList.Add(isPipe ? "1500000" : "5000000");
        psi.ArgumentList.Add("-probesize");
        psi.ArgumentList.Add(isPipe ? "1500000" : "5000000");
        psi.ArgumentList.Add("-allowed_extensions");
        psi.ArgumentList.Add("ALL");
        AddHttpHeaders(psi, headers);
        foreach (var opt in new[] { "-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_on_network_error", "1", "-reconnect_on_http_error", "429,500,502,503,504", "-reconnect_delay_max", "2", "-rw_timeout", "15000000", "-i", streamUrl })
        {
            psi.ArgumentList.Add(opt);
        }
        var hasAltAudio = !string.IsNullOrWhiteSpace(altAudioUrl);
        if (hasAltAudio)
        {
            AddHttpHeaders(psi, headers);
            foreach (var opt in new[] { "-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_on_network_error", "1", "-reconnect_on_http_error", "429,500,502,503,504", "-reconnect_delay_max", "2", "-rw_timeout", "15000000", "-i", altAudioUrl! })
            {
                psi.ArgumentList.Add(opt);
            }
        }

        foreach (var sub in subs)
        {
            AddHttpHeaders(psi, headers);
            psi.ArgumentList.Add("-rw_timeout");
            psi.ArgumentList.Add("15000000");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(sub.Url);
        }

        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add($"0:v:{bestVideoIdx}");
        var isDubOnly = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase);
        List<int>? orderedAudio = null;
        if (audioTracks.Count > 1)
        {
            orderedAudio = MkvDualAudioHelper.BuildOrderedAudioIndices(audioTracks, category);

            foreach (var srcIdx in orderedAudio)
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(bestVideoIdx > 0 ? $"0:p:{bestVideoIdx}:a:{srcIdx}?" : $"0:a:{srcIdx}?");
            }
        }
        else
        {
            var ytFirst = isYtDub && hasAltAudio;
            if (ytFirst)
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add("1:a:0?");
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(bestVideoIdx > 0 ? $"0:p:{bestVideoIdx}:a:0?" : "0:a:0?");
            }
            else
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(bestVideoIdx > 0 ? $"0:p:{bestVideoIdx}:a:0?" : "0:a:0?");
                if (hasAltAudio)
                {
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("1:a:0?");
                }
            }
        }
        var subInputOffset = hasAltAudio ? 2 : 1;
        for (var i = 0; i < subs.Count; i++)
        {
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add($"{i + subInputOffset}:s:0?");
        }

        psi.ArgumentList.Add("-c:v");
        psi.ArgumentList.Add("copy");
        if (isYtDub && hasAltAudio)
        {
            psi.ArgumentList.Add("-c:a:0");
            psi.ArgumentList.Add("aac");
            psi.ArgumentList.Add("-b:a:0");
            psi.ArgumentList.Add("192k");
            psi.ArgumentList.Add("-filter:a:0");
            psi.ArgumentList.Add("dynaudnorm=f=150:g=15:p=0.95");
            psi.ArgumentList.Add("-c:a:1");
            if (isPipe)
            {
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a:1");
                psi.ArgumentList.Add("192k");
            }
            else
            {
                psi.ArgumentList.Add("copy");
            }
        }
        else
        {
            psi.ArgumentList.Add("-c:a");
            if (isPipe)
            {
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a");
                psi.ArgumentList.Add("192k");
            }
            else
            {
                psi.ArgumentList.Add("copy");
            }
        }
        psi.ArgumentList.Add("-c:s");
        psi.ArgumentList.Add("srt");
        if (orderedAudio != null)
        {
            for (var outIdx = 0; outIdx < orderedAudio.Count; outIdx++)
            {
                var track = audioTracks[orderedAudio[outIdx]];
                psi.ArgumentList.Add($"-metadata:s:a:{outIdx}");
                psi.ArgumentList.Add($"language={track.LangCode}");
                psi.ArgumentList.Add($"-metadata:s:a:{outIdx}");
                psi.ArgumentList.Add($"title={track.Title}");
                psi.ArgumentList.Add($"-disposition:a:{outIdx}");
                psi.ArgumentList.Add(outIdx == 0 ? "default" : "0");
            }
        }
        else
        {
            var ytDefault = isYtDub && hasAltAudio;
            psi.ArgumentList.Add("-metadata:s:a:0");
            psi.ArgumentList.Add(isDubOnly || ytDefault ? "language=eng" : "language=jpn");
            psi.ArgumentList.Add("-metadata:s:a:0");
            psi.ArgumentList.Add(ytDefault ? "title=English (YouTube Fan-Dub)" : (isDubOnly ? "title=English (Dub)" : "title=Japanese"));
            psi.ArgumentList.Add("-disposition:a:0");
            psi.ArgumentList.Add("default");
            if (hasAltAudio)
            {
                psi.ArgumentList.Add("-metadata:s:a:1");
                psi.ArgumentList.Add(isDubOnly || ytDefault ? "language=jpn" : "language=eng");
                psi.ArgumentList.Add("-metadata:s:a:1");
                psi.ArgumentList.Add(ytDefault ? "title=Original" : (isDubOnly ? "title=Japanese" : "title=English (Dub)"));
                psi.ArgumentList.Add("-disposition:a:1");
                psi.ArgumentList.Add("0");
            }
        }

        for (var i = 0; i < subs.Count; i++)
        {
            var label = string.IsNullOrWhiteSpace(subs[i].Lang) ? $"Subtitle {i + 1}" : subs[i].Lang!.Trim();
            var langCode = ConsumetMetadataEnricher.MapSubtitleLanguage(label);
            psi.ArgumentList.Add($"-metadata:s:s:{i}");
            psi.ArgumentList.Add($"language={langCode}");
            psi.ArgumentList.Add($"-metadata:s:s:{i}");
            psi.ArgumentList.Add($"title={label}");
            psi.ArgumentList.Add($"-disposition:s:{i}");
            psi.ArgumentList.Add("0");
        }

        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("matroska");
        psi.ArgumentList.Add(outputTarget);
        return psi;
    }

    internal static void AddHttpHeaders(ProcessStartInfo psi, IReadOnlyDictionary<string, string>? headers)
    {
        var ua = headers?
            .FirstOrDefault(pair => string.Equals(pair.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
            .Value;
        psi.ArgumentList.Add("-user_agent");
        psi.ArgumentList.Add(!string.IsNullOrWhiteSpace(ua)
            ? ua!
            : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");

        if (headers is null || headers.Count == 0)
        {
            return;
        }

        var lines = headers
            .Where(pair => !string.Equals(pair.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Key)
                && !string.IsNullOrWhiteSpace(pair.Value))
            .Select(pair => $"{pair.Key}: {pair.Value}")
            .ToArray();
        if (lines.Length > 0)
        {
            psi.ArgumentList.Add("-headers");
            psi.ArgumentList.Add(string.Join("\r\n", lines) + "\r\n");
        }
    }
}
