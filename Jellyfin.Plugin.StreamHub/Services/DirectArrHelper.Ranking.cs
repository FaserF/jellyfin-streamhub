using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Features.Streaming;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectArrHelper
{
    private static readonly Regex ExplicitSeasonRegex = new(
        @"(?:\bSeason\s*(\d+)\b|\b(\d+)(?:st|nd|rd|th)\s+(?:Season|Stage)\b|\b(Second|Third|Fourth|Fifth)\s+(?:Season|Stage)\b|\bS(\d{1,2})\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex RomanSeasonRegex = new(
        @"[\s:\-_]+(II|III|IV|V|VI|VII)(?=\s*(?:$|[:\-]|Part\s*\d|Cour\s*\d))",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TrailingDigitSeasonRegex = new(
        @"^(.+?)\s+([2-9])$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TrailingSeasonSuffixAllRegex = new(
        @"[\s\-_]+(?:\bSeason\s*\d+\b|\b\d+(?:st|nd|rd|th)\s+(?:Season|Stage)\b|\b(?:Second|Third|Fourth|Fifth)\s+(?:Season|Stage)\b|\bPart\s*\d+\b|\b(II|III|IV|V|VI|VII)\b)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PromoOrCrossoverRegex = new(
        @"[×]|\b(?:the\s+Movie|Movie|Film|Tokubetsu-?hen|Ichiban\s+Kuji|OVA|OAD|Preview|Promo|PV|Recap|Special|Collaboration|Collab)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static int? TryExtractExplicitSeason(string? title, string? baseQuery = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var match = ExplicitSeasonRegex.Match(title);
        if (match.Success)
        {
            if (match.Groups[3].Success)
            {
                return match.Groups[3].Value.ToLowerInvariant() switch
                {
                    "second" => 2,
                    "third" => 3,
                    "fourth" => 4,
                    "fifth" => 5,
                    _ => null
                };
            }

            var numStr = match.Groups[1].Success ? match.Groups[1].Value
                : match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[4].Value;
            return int.TryParse(numStr, out var parsed) && parsed > 0 ? parsed : null;
        }

        var trimmed = title.Trim();
        var romanMatch = RomanSeasonRegex.Match(trimmed);
        if (romanMatch.Success)
        {
            var rVal = romanMatch.Groups[1].Value switch
            {
                "II" => 2,
                "III" => 3,
                "IV" => 4,
                "V" => 5,
                "VI" => 6,
                "VII" => 7,
                _ => 0
            };
            if (rVal > 0 && (string.IsNullOrWhiteSpace(baseQuery) || !RomanSeasonRegex.IsMatch(baseQuery.Trim())))
            {
                return rVal;
            }
        }

        if (!trimmed.Contains('/', StringComparison.Ordinal))
        {
            var digitMatch = TrailingDigitSeasonRegex.Match(trimmed);
            if (digitMatch.Success && int.TryParse(digitMatch.Groups[2].Value, out var dVal))
            {
                var qTrim = baseQuery?.Trim();
                if (string.IsNullOrWhiteSpace(qTrim) || !TrailingDigitSeasonRegex.IsMatch(qTrim))
                {
                    return dVal;
                }
            }
        }

        return null;
    }

    internal static string StripSeasonSuffix(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var current = title.Trim();
        for (var i = 0; i < 2; i++)
        {
            var next = TrailingSeasonSuffixAllRegex.Replace(current, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(next) || string.Equals(next, current, StringComparison.Ordinal))
            {
                break;
            }

            current = next;
        }

        return current;
    }

    internal static bool IsSpecialOrOvaTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && PromoOrCrossoverRegex.IsMatch(title);

    /// <summary>
    /// Filters out candidates whose explicit season suffix conflicts with <paramref name="requestedSeason"/>
    /// and ranks remaining candidates so exact base titles / matching seasons appear first.
    /// When <paramref name="requestedSeason"/> is <c>0</c>, only explicit OVA/OAD/Special/Movie titles match.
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
        if (requestedSeason == 0)
        {
            return items
                .Select((item, idx) => (Item: item, Index: idx, CNorm: NormalizeForMatch(item.Title)))
                .Where(x => IsSpecialOrOvaTitle(x.Item.Title) && !TryExtractExplicitSeason(x.Item.Title).HasValue)
                .OrderByDescending(x => !string.IsNullOrEmpty(qNorm) && x.CNorm.StartsWith(qNorm, StringComparison.Ordinal))
                .ThenBy(x => x.Index)
                .Select(x => x.Item)
                .ToList();
        }

        var targetSeason = Math.Max(1, requestedSeason);
        var hasExactSeasonMatch = targetSeason > 1 && items.Any(it => TryExtractExplicitSeason(it.Title, query) == targetSeason);
        var scored = new List<(Anime Item, int Score, int YearKey, int OriginalIndex)>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var explicitSeason = TryExtractExplicitSeason(item.Title, query);
            if (explicitSeason.HasValue && explicitSeason.Value != targetSeason)
            {
                continue;
            }

            // Never leak unnumbered Season 1 entries into Season 2+ searches when an explicit season match exists.
            if (hasExactSeasonMatch && !explicitSeason.HasValue)
            {
                continue;
            }

            var cNorm = NormalizeForMatch(item.Title);
            var score = 0;
            if (explicitSeason == targetSeason)
            {
                score += 150;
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
                score -= 60;
            }
            else if (targetSeason == 1 && !explicitSeason.HasValue && item.Title != null && item.Title.Contains(':'))
            {
                score -= 25;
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

    /// <summary>
    /// Discovers regular franchise seasons (S1, S2, S3, ...) matching <paramref name="query"/>
    /// from an AniList search page, deduplicated by season number and excluding OVAs/movies/specials.
    /// </summary>
    internal static List<(int Season, Anime Item)> DiscoverFranchiseSeasons(
        IReadOnlyList<Anime> items,
        string query,
        Anime? primary = null)
    {
        var bySeason = new Dictionary<int, Anime>();
        if (primary is { Id: > 0 } && !IsSpecialOrOvaTitle(primary.Title))
        {
            bySeason[TryExtractExplicitSeason(primary.Title) ?? 1] = primary;
        }

        if (items is { Count: > 0 })
        {
            var qNorm = NormalizeForMatch(query);
            foreach (var item in items.Where(a => a is { Id: > 0, AvailableEpisodes: > 0 }))
            {
                if (IsSpecialOrOvaTitle(item.Title) || !IsTitleMatch(query, item.Title))
                {
                    continue;
                }

                var season = TryExtractExplicitSeason(item.Title) ?? 1;
                if (bySeason.ContainsKey(season))
                {
                    continue;
                }

                var cNorm = NormalizeForMatch(item.Title);
                if (season == 1 && !string.IsNullOrEmpty(qNorm) && !string.Equals(cNorm, qNorm, StringComparison.Ordinal) && !cNorm.StartsWith(qNorm, StringComparison.Ordinal))
                {
                    continue;
                }

                bySeason[season] = item;
            }
        }

        return bySeason
            .OrderBy(kv => kv.Key)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    private static string NormalizeForMatch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var chars = input.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray();
        return new string(chars);
    }

    private static readonly HashSet<string> TitleStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "into", "that", "this", "season", "part"
    };

    /// <summary>
    /// Validates that an external anime search candidate meaningfully matches the requested title
    /// (preventing false grabs such as matching an unrelated series via AniList search fallbacks).
    /// </summary>
    internal static bool IsTitleMatch(string? query, string? candidateTitle)
    {
        var qNorm = NormalizeForMatch(query);
        var cNorm = NormalizeForMatch(candidateTitle);
        if (string.IsNullOrEmpty(qNorm) || string.IsNullOrEmpty(cNorm))
        {
            return false;
        }

        if (cNorm == qNorm)
        {
            return true;
        }

        // Never treat purely numeric or ultra-short queries (e.g. Sonarr absolute episode q=02)
        // as substring matches against unrelated titles like "Orguss 02".
        var isNumericQuery = qNorm.All(char.IsDigit);
        if (isNumericQuery || qNorm.Length < 3)
        {
            return false;
        }

        if (cNorm.Contains(qNorm, StringComparison.Ordinal) || qNorm.Contains(cNorm, StringComparison.Ordinal))
        {
            return true;
        }

        static string[] Tokenize(string s) =>
            Regex.Split(s.ToLowerInvariant(), @"[^a-z0-9]+")
                .Where(t => t.Length >= 2 && !TitleStopWords.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var qTokens = Tokenize(query!);
        var cTokens = Tokenize(candidateTitle!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (qTokens.Length == 0 || cTokens.Count == 0)
        {
            return false;
        }

        var matched = qTokens.Count(t => cTokens.Contains(t));
        if (qTokens.Length == 1)
        {
            return matched == 1;
        }

        return matched >= (qTokens.Length + 1) / 2;
    }
}
