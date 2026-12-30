using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Features.Streaming;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectArrHelper
{
    private static readonly Regex ExplicitSeasonRegex = new(
        @"(?:\bSeason\s*(\d+)\b|\b(\d+)(?:st|nd|rd|th)\s+Season\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PromoOrCrossoverRegex = new(
        @"[×]|(?::\s*(?:Hitoyoshi|Kumamoto|Collaboration|Collab|Preview|Promo|PV|Recap|Special)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static int? TryExtractExplicitSeason(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var match = ExplicitSeasonRegex.Match(title);
        if (!match.Success)
        {
            return null;
        }

        var numStr = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return int.TryParse(numStr, out var parsed) && parsed > 0 ? parsed : null;
    }

    /// <summary>
    /// Filters out candidates whose explicit season suffix conflicts with <paramref name="requestedSeason"/>
    /// and ranks remaining candidates so exact base titles / matching seasons appear first.
    /// </summary>
    internal static List<Anime> RankAndFilterSeasonCandidates(
        IReadOnlyList<Anime> items,
        string query,
        int requestedSeason)
    {
        if (items == null || items.Count == 0)
        {
            return new List<Anime>();
        }

        var qNorm = NormalizeForMatch(query);
        var targetSeason = Math.Max(1, requestedSeason);
        var scored = new List<(Anime Item, int Score, int YearKey, int OriginalIndex)>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var explicitSeason = TryExtractExplicitSeason(item.Title);
            if (explicitSeason.HasValue && explicitSeason.Value != targetSeason)
            {
                continue;
            }

            var cNorm = NormalizeForMatch(item.Title);
            var score = 0;
            if (targetSeason > 1 && explicitSeason == targetSeason)
            {
                score += 100;
            }
            else if (targetSeason == 1 && !explicitSeason.HasValue)
            {
                score += (!string.IsNullOrEmpty(qNorm) && string.Equals(cNorm, qNorm, StringComparison.Ordinal))
                    ? 100
                    : 60;
            }

            if (!string.IsNullOrEmpty(qNorm) && cNorm.StartsWith(qNorm, StringComparison.Ordinal))
            {
                score += 20;
            }

            if (!string.IsNullOrWhiteSpace(item.Title) && PromoOrCrossoverRegex.IsMatch(item.Title))
            {
                score -= 30;
            }

            var yearKey = targetSeason == 1 ? (item.Year ?? int.MaxValue) : 0;
            scored.Add((item, score, yearKey, i));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.YearKey)
            .ThenBy(x => x.OriginalIndex)
            .Select(x => x.Item)
            .ToList();
    }
}
