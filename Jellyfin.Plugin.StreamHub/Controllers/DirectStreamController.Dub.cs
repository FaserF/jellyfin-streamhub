using System.Collections.Concurrent;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public sealed partial class DirectStreamController
{
    internal static readonly TimeSpan SubFallbackCacheTtl = TimeSpan.FromMinutes(60);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> DecoyHosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan DecoyHostTtl = TimeSpan.FromMinutes(60);

    internal static void ClearDecoyHosts() => DecoyHosts.Clear();

    internal static void RecordDecoyHost(string siteId, string host)
    {
        if (string.IsNullOrWhiteSpace(siteId) || string.IsNullOrWhiteSpace(host)) return;
        DecoyHosts[$"{siteId}|{host}"] = DateTimeOffset.UtcNow.Add(DecoyHostTtl);
    }

    internal static bool IsKnownDecoyHost(string siteId, string host)
    {
        if (string.IsNullOrWhiteSpace(siteId) || string.IsNullOrWhiteSpace(host)) return false;
        var key = $"{siteId}|{host}";
        if (!DecoyHosts.TryGetValue(key, out var expires)) return false;
        if (expires > DateTimeOffset.UtcNow) return true;
        DecoyHosts.TryRemove(key, out _);
        return false;
    }

    internal static IReadOnlyList<ResolvedVideo> OrderNonDecoyFirst(IReadOnlyList<ResolvedVideo> videos, string siteId)
        => videos.Count <= 1 ? videos : videos.OrderBy(v => IsKnownDecoyHost(siteId, v.Url.Host) ? 1 : 0).ToArray();

    internal static string BuildAnimeCacheKey(int aniListId, string epStr, bool preferEng, bool hasEngDub)
    {
        if (!preferEng)
        {
            return $"anime_{aniListId}_{epStr}_sub_v2";
        }

        return hasEngDub
            ? $"anime_{aniListId}_{epStr}_dub_v2"
            : $"anime_{aniListId}_{epStr}_sub_fallback_v2";
    }

    internal static bool IsProbeByteRange(string? rangeHeader)
    {
        if (string.IsNullOrWhiteSpace(rangeHeader))
        {
            return false;
        }

        if (!ProgressiveFileStreamer.TryParseRangeStart(rangeHeader, out var startOffset, out var endOffset))
        {
            return false;
        }

        return startOffset == 0 && endOffset is >= 0 and <= 4095;
    }

    internal static bool IsCacheFileExpired(string cachePath, TimeSpan? maxCacheAge)
    {
        if (!maxCacheAge.HasValue || maxCacheAge.Value <= TimeSpan.Zero || !System.IO.File.Exists(cachePath))
        {
            return false;
        }

        return DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(cachePath) > maxCacheAge.Value;
    }
}
