using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Selects EN/DE display and folder titles over Japanese script or romaji titles,
/// keeping romaji/native names strictly for &lt;originaltitle&gt;.
/// </summary>
internal static class ConsumetTitleResolver
{
    private static readonly Regex JapaneseScriptRegex = new(
        @"[\u3040-\u309F\u30A0-\u30FF\u31F0-\u31FF\u4E00-\u9FFF]",
        RegexOptions.Compiled);

    private static readonly Regex RomajiParticleRegex = new(
        @"\b(?:no|wa|ga|wo|ni|de|to|e|kara|made|kedo|desu|chan|san|kun|sama)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RomajiKeywordRegex = new(
        @"\b(?:tensei|kizoku|kantei|nariagaru|kusuriya|hitorigoto|ningen|fushin|boukensha|sekai|sukuu|hakarenai|kitan|shonen|shounen|shoujo|isekai|maou|yuusha|mahou|monogatari|densetsu|nikki|kouryaku|megami|hen|tachi|desu|naru|kimi|boku|ore|watashi|kanojo)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonAlphaNumRegex = new(
        @"[^a-z0-9]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TrailingYearRegex = new(
        @"\s*\((?:19|20)\d{2}\)\s*$",
        RegexOptions.Compiled);

    internal static bool ContainsJapaneseScript(string? text) =>
        !string.IsNullOrWhiteSpace(text) && JapaneseScriptRegex.IsMatch(text);

    internal static bool LooksLikeRomaji(string? title, string? romaji)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }

        if (ContainsJapaneseScript(title))
        {
            return true;
        }

        var normTitle = NormalizeComparisonKey(title);
        if (string.IsNullOrEmpty(normTitle))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(romaji) &&
            string.Equals(normTitle, NormalizeComparisonKey(romaji), StringComparison.Ordinal))
        {
            return true;
        }

        // Heuristic: >= 2 strong Japanese particles, or >= 1 particle + romaji keyword, or >= 2 romaji keywords,
        // in a Latin title without common English glue words.
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length >= 2)
        {
            var particleHits = words.Count(w => RomajiParticleRegex.IsMatch(w));
            var keywordHits = words.Count(w => RomajiKeywordRegex.IsMatch(w));
            var hasEnglishWord = words.Any(w => w.Equals("the", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("and", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("of", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("in", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("for", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("with", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("from", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("my", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("a", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("an", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("who", StringComparison.OrdinalIgnoreCase) ||
                                                w.Equals("will", StringComparison.OrdinalIgnoreCase));
            if (!hasEnglishWord && (particleHits >= 2 || (particleHits >= 1 && keywordHits >= 1) || keywordHits >= 2))
            {
                return true;
            }
        }

        return false;
    }

    internal static string ResolvePreferredLanguage()
    {
        var configured = Plugin.Instance?.Configuration?.ConsumetPreferredTitleLanguage;
        return string.IsNullOrWhiteSpace(configured) ? "en" : configured.Trim().ToLowerInvariant();
    }

    internal static string SelectPreferredTitle(
        string? canonicalFolderTitle,
        string? localizedTmdbTitle,
        string? anilistEnglish,
        string? jikanEnglish,
        string? parentEnglish,
        string? romaji,
        string fallback,
        string? preferredLanguage = null,
        string? nativeTitle = null)
    {
        var lang = string.IsNullOrWhiteSpace(preferredLanguage)
            ? ResolvePreferredLanguage()
            : preferredLanguage.Trim().ToLowerInvariant();

        if (lang is "native" or "ja" or "jp" or "ja-jp")
        {
            foreach (var raw in new[] { nativeTitle, romaji, anilistEnglish, jikanEnglish, canonicalFolderTitle, localizedTmdbTitle, parentEnglish, fallback })
            {
                var candidate = CleanCandidate(raw);
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    return candidate;
                }
            }

            return fallback;
        }

        if (lang is "romaji" or "x-jat")
        {
            foreach (var raw in new[] { romaji, anilistEnglish, jikanEnglish, canonicalFolderTitle, localizedTmdbTitle, parentEnglish, fallback })
            {
                var candidate = CleanCandidate(raw);
                if (!string.IsNullOrWhiteSpace(candidate) && !ContainsJapaneseScript(candidate))
                {
                    return candidate;
                }
            }

            return CleanCandidate(romaji) ?? fallback;
        }

        var isEnglish = lang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        string?[] candidates = isEnglish
            ?
            [
                canonicalFolderTitle,
                anilistEnglish,
                jikanEnglish,
                parentEnglish,
                localizedTmdbTitle,
            ]
            :
            [
                localizedTmdbTitle,
                canonicalFolderTitle,
                anilistEnglish,
                jikanEnglish,
                parentEnglish,
            ];

        // Pass 1: strictly prefer a clean EN/localized (non-CJK, non-romaji) title.
        foreach (var raw in candidates)
        {
            var candidate = CleanCandidate(raw);
            if (!string.IsNullOrWhiteSpace(candidate) &&
                !ContainsJapaneseScript(candidate) &&
                !LooksLikeRomaji(candidate, romaji))
            {
                return candidate;
            }
        }

        // Pass 2: accept any non-CJK candidate before falling back to romaji/raw.
        foreach (var raw in candidates)
        {
            var candidate = CleanCandidate(raw);
            if (!string.IsNullOrWhiteSpace(candidate) && !ContainsJapaneseScript(candidate))
            {
                return candidate;
            }
        }

        var cleanFallback = CleanCandidate(fallback);
        if (!string.IsNullOrWhiteSpace(cleanFallback) && !ContainsJapaneseScript(cleanFallback))
        {
            return cleanFallback;
        }

        var cleanRomaji = CleanCandidate(romaji);
        if (!string.IsNullOrWhiteSpace(cleanRomaji) && !ContainsJapaneseScript(cleanRomaji))
        {
            return cleanRomaji;
        }

        return cleanFallback ?? cleanRomaji ?? fallback;
    }

    private static string? CleanCandidate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return TrailingYearRegex.Replace(value.Trim(), string.Empty).Trim();
    }

    internal static string NormalizeComparisonKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var stripped = TrailingYearRegex.Replace(value.Trim(), string.Empty);
        return NonAlphaNumRegex.Replace(stripped, string.Empty).ToLowerInvariant();
    }
}
