using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Centralizes stream deduplication and consistent quality ranking across all Film and Anime providers.
/// </summary>
public static class UnifiedStreamDeduplicator
{
    private static readonly HashSet<string> EphemeralQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "sig", "signature", "exp", "expires", "cb", "t", "timestamp"
    };

    /// <summary>
    /// Computes a stable canonical key for a stream URL by stripping volatile signing query parameters.
    /// </summary>
    public static string CanonicalStreamKey(Uri? uri)
    {
        if (uri is null)
        {
            return string.Empty;
        }

        var basePart = $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}{uri.AbsolutePath.TrimEnd('/')}";
        if (string.IsNullOrEmpty(uri.Query) || uri.Query == "?")
        {
            return basePart;
        }

        var kept = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair =>
            {
                var idx = pair.IndexOf('=');
                var key = idx >= 0 ? pair[..idx] : pair;
                return (Key: key, Raw: pair);
            })
            .Where(p => !EphemeralQueryKeys.Contains(p.Key))
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => p.Raw)
            .ToArray();

        return kept.Length > 0 ? $"{basePart}?{string.Join('&', kept)}" : basePart;
    }

    /// <summary>
    /// Removes duplicate resolved videos (same canonical URL) while keeping the richest entry first.
    /// </summary>
    public static IReadOnlyList<ResolvedVideo> DeduplicateVideos(IEnumerable<ResolvedVideo> videos)
    {
        var best = new Dictionary<string, ResolvedVideo>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        foreach (var video in videos)
        {
            var key = CanonicalStreamKey(video.Url);
            if (!best.TryGetValue(key, out var existing))
            {
                best[key] = video;
                order.Add(key);
                continue;
            }

            var existingSubs = existing.Subtitles?.Count ?? 0;
            var newSubs = video.Subtitles?.Count ?? 0;
            if (newSubs > existingSubs)
            {
                best[key] = video;
            }
        }

        return order.Select(k => best[k]).ToArray();
    }

    /// <summary>
    /// Deduplicates and ranks film versions consistently across all providers.
    /// </summary>
    public static IReadOnlyList<FilmVersion> DeduplicateAndRank(
        IEnumerable<FilmVersion> versions,
        int? maxHeight,
        bool preferH264,
        bool deduplicate = true)
    {
        var order = StreamingProviderCatalog.OrderFor(StreamingProviderKind.Film);
        var ranked = versions
            .Where(v => v.Videos.Count > 0)
            .OrderBy(v => maxHeight is { } cap && v.Height > cap ? 1 : 0)
            .ThenByDescending(v => v.Height)
            .ThenByDescending(v => preferH264 && v.H264 == true)
            .ThenByDescending(v => v.Videos[0].Subtitles?.Count ?? 0)
            .ThenBy(v => Array.IndexOf(order, v.Source.Id) is var idx and >= 0 ? idx : order.Length)
            .ThenBy(v => v.Took)
            .ToList();

        if (!deduplicate)
        {
            return ranked;
        }

        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<FilmVersion>(ranked.Count);

        foreach (var version in ranked)
        {
            var urlKey = CanonicalStreamKey(version.Videos[0].Url);
            var profileKey = $"{version.Source.Id}:{version.Height}:{(version.H264.HasValue ? (version.H264.Value ? "h264" : "hevc") : "unk")}";
            if (seenUrls.Add(urlKey) && seenProfiles.Add(profileKey))
            {
                unique.Add(version);
            }
        }

        return unique;
    }

    /// <summary>
    /// Returns true when a remote stream height is strictly better than or equal to the local resolution,
    /// helping Seerr scans skip lower-quality duplicates.
    /// </summary>
    public static bool IsQualityUpgradeOrMatch(int candidateHeight, int localHeight)
    {
        if (localHeight <= 0)
        {
            return true;
        }

        return candidateHeight >= localHeight;
    }
}
