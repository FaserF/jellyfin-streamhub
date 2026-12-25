using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

public sealed partial class JellyfinNewsletterService
{
    private static readonly Regex ProfilePathRegex = new(
        @"(?:/|\\)profiles(?:/|\\)([^/\\]+)(?:/|\\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StreamSubfolderRegex = new(
        @"(?:/|\\)streams(?:/|\\)([^/\\]+)(?:/|\\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LibraryParenSourceRegex = new(
        @"\(([^()]+)\)\s*$",
        RegexOptions.Compiled);

    public static string ResolveSourceLabel(BaseItem item, string folderName)
    {
        var path = (item.Path ?? string.Empty).Replace('\\', '/');

        if (item.Tags != null)
        {
            foreach (var tag in item.Tags)
            {
                if (!string.IsNullOrWhiteSpace(tag) &&
                    tag.StartsWith("Remote Source:", StringComparison.OrdinalIgnoreCase))
                {
                    var label = tag["Remote Source:".Length..].Trim();
                    if (!string.IsNullOrWhiteSpace(label)) return label;
                }
            }
        }

        var nfoSource = ReadRemoteSourceFromNfo(path, item is Movie);
        if (!string.IsNullOrWhiteSpace(nfoSource)) return nfoSource;

        var profileMatch = ProfilePathRegex.Match(path);
        if (profileMatch.Success) return FormatSlugLabel(profileMatch.Groups[1].Value);

        if (!string.IsNullOrWhiteSpace(folderName))
        {
            var parenMatch = LibraryParenSourceRegex.Match(folderName.Trim());
            if (parenMatch.Success) return parenMatch.Groups[1].Value.Trim();
        }

        var streamMatch = StreamSubfolderRegex.Match(path);
        if (streamMatch.Success)
        {
            var sub = streamMatch.Groups[1].Value;
            if (!sub.Equals("movies", StringComparison.OrdinalIgnoreCase) &&
                !sub.Equals("tv", StringComparison.OrdinalIgnoreCase))
            {
                return FormatSlugLabel(sub);
            }
        }

        if (folderName.Contains("Emby", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/emby/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("[EmbyMovie-", StringComparison.OrdinalIgnoreCase) ||
            (item.Tags?.Any(t => string.Equals(t, "Emby-Federated", StringComparison.OrdinalIgnoreCase)) == true))
        {
            return "Emby";
        }

        if (AnimeKaiNfoReader.IsAnimeKaiPath(path)) return "AnimeKai";

        if (path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            try
            {
                var strmUrl = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (strmUrl.Contains("/StreamHub/DirectStream/", StringComparison.OrdinalIgnoreCase) ||
                    strmUrl.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase))
                {
                    return "AnimeKai";
                }

                if (strmUrl.Contains("/emby/", StringComparison.OrdinalIgnoreCase)) return "Emby";
            }
            catch (IOException)
            {
                // Ignore transient mount error
            }
        }

        return "Local";
    }

    internal static bool IsUserInList(string? listCsv, params string?[] candidates)
    {
        if (string.IsNullOrWhiteSpace(listCsv)) return false;
        var entries = SplitCsv(listCsv);
        if (entries.Count == 0) return false;

        foreach (var rawCandidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(rawCandidate)) continue;
            var candidate = rawCandidate.Trim();
            var atIdx = candidate.IndexOf('@', StringComparison.Ordinal);
            var localPart = atIdx > 0 ? candidate[..atIdx].Trim() : null;

            foreach (var entry in entries)
            {
                if (string.Equals(entry, candidate, StringComparison.OrdinalIgnoreCase)) return true;
                if (!string.IsNullOrEmpty(localPart) && string.Equals(entry, localPart, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    internal static bool ResolveEffectiveIncludeAnime(
        string? username,
        string? email,
        NewsletterUserPreference? pref,
        PluginConfiguration config,
        double? animeAffinityRatio = null)
    {
        if (pref?.IncludeAnime.HasValue == true)
        {
            return pref.IncludeAnime.Value;
        }

        if (IsUserInList(config.NewsletterAnimeOptOutUsers, username, email))
        {
            return false;
        }

        if (!config.NewsletterExcludeAnime)
        {
            return true;
        }

        // Dynamic anime-fan override: when AI personalization is enabled and the user watches >= 20% anime,
        // include anime arrivals even if the global default excludes anime.
        return config.NewsletterEnableAiPersonalization && animeAffinityRatio is >= 0.20;
    }

    internal static bool IsWithinFrequencyCooldown(string? frequency, DateTime? lastSentUtc, DateTime nowUtc)
    {
        if (!lastSentUtc.HasValue) return false;
        var minDays = (frequency ?? "weekly").Trim().ToLowerInvariant() switch
        {
            "monthly" => 29.5,
            "biweekly" => 13.5,
            _ => 6.5
        };
        return (nowUtc.ToUniversalTime() - lastSentUtc.Value.ToUniversalTime()).TotalDays < minDays;
    }

    internal static string? FormatEpisodeRange(IEnumerable<(int? Season, int? Episode)> episodes)
    {
        var ordered = episodes
            .Where(e => e.Episode.HasValue && e.Episode.Value > 0)
            .Select(e => (Season: Math.Max(0, e.Season ?? 1), Episode: e.Episode!.Value))
            .Distinct()
            .OrderBy(e => e.Season)
            .ThenBy(e => e.Episode)
            .ToList();

        if (ordered.Count == 0) return null;
        var first = ordered[0];
        var last = ordered[^1];
        if (ordered.Count == 1) return $"S{first.Season:D2}E{first.Episode:D2}";
        if (first.Season == last.Season) return $"S{first.Season:D2}E{first.Episode:D2}–E{last.Episode:D2}";
        return $"S{first.Season:D2}E{first.Episode:D2}–S{last.Season:D2}E{last.Episode:D2}";
    }

    internal static bool IsItemAnime(BaseItem item, string folderName, string sourceLabel)
    {
        var path = item.Path ?? string.Empty;
        if (AnimeKaiNfoReader.IsAnimeKaiPath(path) ||
            string.Equals(sourceLabel, "AnimeKai", StringComparison.OrdinalIgnoreCase) ||
            folderName.Contains("Anime", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var genres = item.Genres ?? Array.Empty<string>();
        var tags = item.Tags ?? Array.Empty<string>();
        if (genres.Any(g => g.Contains("Anime", StringComparison.OrdinalIgnoreCase)) ||
            tags.Any(t => t.Contains("Anime", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var isAnimation = genres.Any(g => string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase));
        return isAnimation && string.Equals(item.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesConsumetExcludedShows(string? title, string? path, string? excludedShowsCsv)
    {
        if (string.IsNullOrWhiteSpace(excludedShowsCsv)) return false;
        var tokens = SplitCsv(excludedShowsCsv);
        if (tokens.Count == 0) return false;

        var normTitle = NormalizeAlphaNum(title);
        var normPath = NormalizeAlphaNum(path);
        foreach (var token in tokens)
        {
            if ((!string.IsNullOrWhiteSpace(title) && title.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(path) && path.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            var normToken = NormalizeAlphaNum(token);
            if (normToken.Length >= 3 &&
                (normTitle.Contains(normToken, StringComparison.Ordinal) ||
                 normPath.Contains(normToken, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeAlphaNum(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    private static string? ReadRemoteSourceFromNfo(string itemPath, bool isMovie)
    {
        if (string.IsNullOrWhiteSpace(itemPath)) return null;

        string? nfoPath = null;
        if (isMovie)
        {
            var dir = Path.GetDirectoryName(itemPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var sidecar = Path.ChangeExtension(itemPath, ".nfo");
                var movieNfo = Path.Combine(dir, "movie.nfo");
                nfoPath = File.Exists(sidecar) ? sidecar : (File.Exists(movieNfo) ? movieNfo : null);
            }
        }
        else if (Directory.Exists(itemPath))
        {
            var showNfo = Path.Combine(itemPath, "tvshow.nfo");
            if (File.Exists(showNfo)) nfoPath = showNfo;
        }

        if (string.IsNullOrWhiteSpace(nfoPath)) return null;

        try
        {
            var doc = System.Xml.Linq.XDocument.Load(nfoPath);
            var tagVal = doc.Root?.Elements("tag")
                .Select(e => e.Value?.Trim())
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) &&
                                     v.StartsWith("Remote Source:", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(tagVal)) return tagVal["Remote Source:".Length..].Trim();

            if (doc.Root?.Elements("tag").Any(e => string.Equals(e.Value?.Trim(), "Emby-Federated", StringComparison.OrdinalIgnoreCase)) == true)
            {
                return "Emby";
            }
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            return null;
        }

        return null;
    }

    private static string FormatSlugLabel(string slug)
    {
        var cleaned = slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return string.IsNullOrWhiteSpace(cleaned)
            ? "Remote"
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(cleaned.ToLowerInvariant());
    }

    internal bool IsExcluded(
        BaseItem item,
        string folderName,
        string sourceLabel,
        PluginConfiguration config,
        IReadOnlyList<string> excludedLibraries,
        IReadOnlyList<string> excludedPaths,
        IReadOnlyList<string> excludedGenres,
        bool skipAnimeExclusion = false)
    {
        if (config.NewsletterMinReleaseYear > 0 &&
            item.ProductionYear.HasValue &&
            item.ProductionYear.Value > 0 &&
            item.ProductionYear.Value < config.NewsletterMinReleaseYear)
        {
            return true;
        }

        var includedLibraries = SplitCsv(config.NewsletterIncludedLibraries);
        if (includedLibraries.Count > 0 &&
            !includedLibraries.Any(lib => folderName.Contains(lib, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var includedSources = SplitCsv(config.NewsletterIncludedSources);
        if (includedSources.Count > 0 &&
            !includedSources.Any(s => string.Equals(s, sourceLabel, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var excludedSources = SplitCsv(config.NewsletterExcludedSources);
        if (excludedSources.Any(s => string.Equals(s, sourceLabel, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var path = item.Path ?? string.Empty;
        var title = item.Name ?? string.Empty;
        var excludedTitles = SplitCsv(config.NewsletterExcludedTitles);
        if (excludedTitles.Any(t => title.Contains(t, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (MatchesConsumetExcludedShows(title, path, config.ConsumetExcludedShows))
        {
            return true;
        }

        var miscLibrary = string.IsNullOrWhiteSpace(config.MiscLibraryName) ? "Z-Misc" : config.MiscLibraryName.Trim();
        var miscPath = string.IsNullOrWhiteSpace(config.MiscStoragePath) ? "/data/z-misc" : config.MiscStoragePath.Trim();
        var miscTag = string.IsNullOrWhiteSpace(config.MiscItemTag) ? "hidden-user" : config.MiscItemTag.Trim();
        if (string.Equals(folderName, miscLibrary, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(path) && path.Contains(miscPath, StringComparison.OrdinalIgnoreCase)) ||
            (item.Tags ?? Array.Empty<string>()).Any(t => string.Equals(t, miscTag, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (config.NewsletterExcludeYouTube &&
            (path.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
             folderName.Contains("YouTube", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (excludedLibraries.Any(lib => folderName.Contains(lib, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (excludedPaths.Any(p =>
                path.Contains(p, StringComparison.OrdinalIgnoreCase) ||
                folderName.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var genres = item.Genres ?? Array.Empty<string>();
        var tags = item.Tags ?? Array.Empty<string>();
        foreach (var g in excludedGenres)
        {
            if (skipAnimeExclusion && string.Equals(g, "Anime", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (genres.Any(ig => ig.Contains(g, StringComparison.OrdinalIgnoreCase)) ||
                tags.Any(it => it.Contains(g, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        if (!skipAnimeExclusion && config.NewsletterExcludeAnime && IsItemAnime(item, folderName, sourceLabel))
        {
            return true;
        }

        return false;
    }
}
