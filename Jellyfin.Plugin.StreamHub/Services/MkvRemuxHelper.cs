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
internal static partial class MkvRemuxHelper
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RemuxLocks = new();
    private static readonly ConcurrentDictionary<string, DateTime> RecentLiveStreams = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, int AltBestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)> InputCache = new();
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

}
