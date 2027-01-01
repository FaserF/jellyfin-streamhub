using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Accent-folded franchise exclusion matching, canonical franchise key normalization,
/// and strict per-franchise deduplication helpers.
/// </summary>
public static class FranchiseMatcher
{
    public const string ExcludedFranchiseReason = "excluded_franchise";

    private static readonly Regex NonAlnumRegex = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex LeadingArticleRegex = new(@"^(?:the|a|an)\s+", RegexOptions.Compiled);
    private static readonly Regex SubtitleSplitRegex = new(@"\s*(?::|\s[-–—]\s)\s*", RegexOptions.Compiled);
    private static readonly Regex EmbeddedCoreRegex = new(
        @"\b(dragon ball|pokemon|digimon|yu gi oh|sailor moon|one piece|bleach|naruto|fate stay night|sword art online|my hero academia|attack on titan|demon slayer|jujutsu kaisen|hunter x hunter|fullmetal alchemist|gundam|jojo s bizarre adventure|re zero|konosuba|mushoku tensei)\b",
        RegexOptions.Compiled);
    private static readonly Regex TrailingFranchiseSuffixRegex = new(
        @"\s+(?:season\s*\d+|part\s*\d+|movie\s*\d*|cour\s*\d+|s\d+|z|gt|kai|super|daima|heroes|shippuden|brotherhood|next\s+generations|horizons|journeys|concierge|origins|reloaded|revolution|final|special|ova|ona)$",
        RegexOptions.Compiled);

    /// <summary>
    /// Strips diacritics (e.g. Pokémon → pokemon), lowercases, and collapses non-alphanumeric runs to single spaces.
    /// </summary>
    public static string NormalizeFolded(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = TasteProfileHelpers.CleanDisplayTitle(raw);
        var decomposed = cleaned.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        var ascii = sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        return NonAlnumRegex.Replace(ascii, " ").Trim();
    }

    /// <summary>
    /// Extracts normalized per-user franchise exclusion patterns (<c>Reason == "excluded_franchise"</c>).
    /// </summary>
    public static IReadOnlyList<string> BuildFranchisePatterns(IReadOnlyCollection<DismissedTitleEntry>? dismissed)
    {
        if (dismissed == null || dismissed.Count == 0)
        {
            return Array.Empty<string>();
        }

        return dismissed
            .Where(d => string.Equals(d.Reason, ExcludedFranchiseReason, StringComparison.OrdinalIgnoreCase))
            .Select(d => NormalizeFolded(d.Title))
            .Where(k => k.Length >= 4)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Returns true if <paramref name="title"/> matches any normalized franchise exclusion pattern on word boundaries
    /// (e.g. pattern <c>dragon ball</c> matches <c>Super Dragon Ball Heroes</c> and <c>Dragon Ball Super</c>;
    /// <c>pokemon</c> matches <c>Pokémon Horizons</c>).
    /// </summary>
    public static bool IsFranchiseExcluded(string? title, IReadOnlyCollection<string>? patterns)
    {
        if (string.IsNullOrWhiteSpace(title) || patterns == null || patterns.Count == 0)
        {
            return false;
        }

        var folded = NormalizeFolded(title);
        if (folded.Length == 0)
        {
            return false;
        }

        var paddedTitle = $" {folded} ";
        foreach (var rawPattern in patterns)
        {
            var pattern = NormalizeFolded(rawPattern);
            if (pattern.Length >= 4 && paddedTitle.Contains($" {pattern} ", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Computes a canonical franchise key collapsing subtitles, diacritics, trailing variant tags,
    /// and known multi-word franchise cores (e.g. <c>Super Dragon Ball Heroes</c> and <c>Dragon Ball Super</c> → <c>dragon ball</c>).
    /// </summary>
    public static string CanonicalizeFranchiseKey(string? title)
    {
        var folded = NormalizeFolded(title);
        if (folded.Length == 0)
        {
            return string.Empty;
        }

        var coreMatch = EmbeddedCoreRegex.Match(folded);
        if (coreMatch.Success)
        {
            return coreMatch.Groups[1].Value;
        }

        var baseTitle = SubtitleSplitRegex.Split(TasteProfileHelpers.CleanDisplayTitle(title ?? string.Empty))[0];
        var baseFolded = LeadingArticleRegex.Replace(NormalizeFolded(baseTitle), string.Empty).Trim();
        for (var i = 0; i < 3; i++)
        {
            var next = TrailingFranchiseSuffixRegex.Replace(baseFolded, string.Empty).Trim();
            if (next.Length < 4 || next == baseFolded)
            {
                break;
            }

            baseFolded = next;
        }

        if (baseFolded.Length >= 4)
        {
            return baseFolded;
        }

        return RecommendationGenreHelpers.NormalizeFranchiseKey(title ?? string.Empty);
    }

    /// <summary>
    /// Keeps at most one item per canonical franchise key, preserving caller order.
    /// </summary>
    public static List<T> EnforceOnePerFranchise<T>(
        IEnumerable<T> ordered,
        Func<T, string> titleSelector,
        int limit)
    {
        var result = new List<T>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ordered)
        {
            if (limit > 0 && result.Count >= limit)
            {
                break;
            }

            var title = titleSelector(item);
            var key = CanonicalizeFranchiseKey(title);
            if (key.Length > 0 && !seen.Add(key))
            {
                continue;
            }

            result.Add(item);
        }

        return result;
    }
}
