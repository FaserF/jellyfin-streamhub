using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Shared helpers for direct Anime streaming sources (title normalization, HTTPS stream validation, and deduplication).
/// </summary>
public static class AnimeSourceHelpers
{
    private static readonly Regex NonAlnum = new(@"[^a-z0-9]+", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    public static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title)
            ? string.Empty
            : NonAlnum.Replace(title.Trim().ToLowerInvariant(), " ").Trim();

    public static IReadOnlyList<ResolvedVideo> FilterAndDeduplicate(IEnumerable<ResolvedVideo> videos) =>
        UnifiedStreamDeduplicator.DeduplicateVideos(
            videos.Where(v => v.Url.Scheme == Uri.UriSchemeHttps));
}
