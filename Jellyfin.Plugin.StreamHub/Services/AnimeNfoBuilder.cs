using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// NFO XML metadata serialization helper for anime fan-edits and recuts.
/// </summary>
internal static class AnimeNfoBuilder
{
    internal static string BuildTvShowNfo(
        string title,
        string plot,
        string? originalTitle = null,
        IEnumerable<string>? genres = null,
        string? studio = null,
        string? posterUrl = null,
        string? tvdbId = null,
        string? imdbId = null,
        double? imdbRating = null,
        string? tmdbId = null,
        int? year = null)
    {
        var hasValidPlot = IsValidPlot(plot);
        var hasProviderId = !string.IsNullOrWhiteSpace(tvdbId) ||
            !string.IsNullOrWhiteSpace(imdbId) ||
            !string.IsNullOrWhiteSpace(tmdbId);
        var elements = new List<object>
        {
            new XElement("title", title),
            new XElement("originaltitle", originalTitle ?? title),
            new XElement("showtitle", title),
            new XElement("plot", hasValidPlot ? plot : string.Empty),
            new XElement("studio", studio ?? "Anime Kai & Fan-Edits"),
            new XElement("status", "Continuing"),
            new XElement("lockdata", "false")
        };

        if (year is > 1900)
        {
            elements.Add(new XElement("year", year.Value));
            elements.Add(new XElement("premiered", $"{year.Value}-01-01"));
        }

        if (!string.IsNullOrWhiteSpace(tvdbId))
        {
            elements.Add(new XElement("uniqueid", new XAttribute("type", "tvdb"), new XAttribute("default", !string.IsNullOrWhiteSpace(imdbId) ? "false" : "true"), tvdbId));
            elements.Add(new XElement("tvdbid", tvdbId));
        }

        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            elements.Add(new XElement("uniqueid", new XAttribute("type", "imdb"), new XAttribute("default", "true"), imdbId));
            elements.Add(new XElement("imdbid", imdbId));
        }

        if (!string.IsNullOrWhiteSpace(tmdbId))
        {
            elements.Add(new XElement("uniqueid", new XAttribute("type", "tmdb"), new XAttribute("default", "false"), tmdbId));
            elements.Add(new XElement("tmdbid", tmdbId));
        }

        if (imdbRating.HasValue && imdbRating.Value > 0)
        {
            elements.Add(new XElement("ratings",
                new XElement("rating",
                    new XAttribute("name", "imdb"),
                    new XAttribute("max", "10"),
                    new XAttribute("default", "true"),
                    new XElement("value", imdbRating.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)),
                    new XElement("votes", "0"))));
        }

        if (genres != null)
        {
            foreach (var g in genres)
            {
                elements.Add(new XElement("genre", g));
            }
        }
        else
        {
            elements.Add(new XElement("genre", "Animation"));
            elements.Add(new XElement("genre", "Anime"));
            elements.Add(new XElement("genre", "Action"));
        }

        if (IsValidImageUrl(posterUrl))
        {
            elements.Add(new XElement("thumb", new XAttribute("aspect", "poster"), posterUrl));
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("tvshow", elements));

        return doc.Declaration + Environment.NewLine + doc;
    }

    internal static string BuildMovieNfo(
        string title,
        string plot,
        string? originalTitle = null,
        IEnumerable<string>? genres = null,
        string? studio = null,
        string? posterUrl = null,
        string? imdbId = null,
        double? imdbRating = null,
        string? tmdbId = null,
        int? year = null,
        int? runtimeMinutes = null)
    {
        var hasValidPlot = IsValidPlot(plot);
        var elements = new List<object>
        {
            new XElement("title", title),
            new XElement("originaltitle", originalTitle ?? title),
            new XElement("plot", hasValidPlot ? plot : string.Empty),
            new XElement("studio", studio ?? "Anime Kai & Fan-Edits"),
            new XElement("lockdata", "false")
        };

        if (year is > 1900)
        {
            elements.Add(new XElement("year", year.Value));
        }

        if (runtimeMinutes is > 0)
        {
            elements.Add(new XElement("runtime", runtimeMinutes.Value));
        }

        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            elements.Add(new XElement("uniqueid", new XAttribute("type", "imdb"), new XAttribute("default", "true"), imdbId));
            elements.Add(new XElement("imdbid", imdbId));
        }

        if (!string.IsNullOrWhiteSpace(tmdbId))
        {
            elements.Add(new XElement("uniqueid", new XAttribute("type", "tmdb"), new XAttribute("default", string.IsNullOrWhiteSpace(imdbId) ? "true" : "false"), tmdbId));
            elements.Add(new XElement("tmdbid", tmdbId));
        }

        if (imdbRating.HasValue && imdbRating.Value > 0)
        {
            elements.Add(new XElement("ratings",
                new XElement("rating",
                    new XAttribute("name", "imdb"),
                    new XAttribute("max", "10"),
                    new XAttribute("default", "true"),
                    new XElement("value", imdbRating.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)),
                    new XElement("votes", "0"))));
        }

        if (genres != null)
        {
            foreach (var g in genres)
            {
                elements.Add(new XElement("genre", g));
            }
        }
        else
        {
            elements.Add(new XElement("genre", "Animation"));
            elements.Add(new XElement("genre", "Anime"));
        }

        if (IsValidImageUrl(posterUrl))
        {
            elements.Add(new XElement("thumb", new XAttribute("aspect", "poster"), posterUrl));
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("movie", elements));

        return doc.Declaration + Environment.NewLine + doc;
    }

    internal static bool IsValidPlot(string? plot)
    {
        if (string.IsNullOrWhiteSpace(plot))
        {
            return false;
        }

        var trimmed = plot.Trim();
        return !trimmed.StartsWith("Streamed via ", StringComparison.OrdinalIgnoreCase) &&
               !trimmed.Contains("Created by FileFlows", StringComparison.OrdinalIgnoreCase) &&
               !trimmed.Contains("fileflows.com", StringComparison.OrdinalIgnoreCase) &&
               !trimmed.StartsWith("Encoded by ", StringComparison.OrdinalIgnoreCase) &&
               !trimmed.StartsWith("Converted by ", StringComparison.OrdinalIgnoreCase) &&
               !trimmed.StartsWith("Muxed by ", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsGenericOrBrokenEpisodeTitle(string? title, string? showTitle = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }

        var t = title.Trim();
        if (!string.IsNullOrWhiteSpace(showTitle) &&
            string.Equals(t, showTitle.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return System.Text.RegularExpressions.Regex.IsMatch(
            t,
            @"^(?:Episode|Folge|Ep\.?)\s*\d+$|^S\d{1,2}E\d{1,3}$|-\s*S\d{1,2}E\d{1,3}(?:\s*-\s*(?:Episode|Folge|Ep\.?)\s*\d+)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    internal static string? StripEpisodeCodePrefix(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var trimmed = title.Trim();
        var stripped = System.Text.RegularExpressions.Regex.Replace(
            trimmed,
            @"^S\d{1,2}E\d{1,3}\s*[-–—:]\s*",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(stripped) ? null : stripped;
    }

    private static readonly System.Text.RegularExpressions.Regex ReleaseTokenRx = new(
        @"(?:\b(?:2160p|1080p|720p|480p|Blu-?Ray|BDRip|BD\s+Remux|WEB-?DL|WEBRip|HDTV|REMUX|x264|x265|HEVC|H\.?26[45]|FLAC|Opus|AAC|DDP\d*(?:\.\d)?|AC3|Dual[- ]Audio|Multi[- ]Audio|MSubs|VOSTFR|UNCENSORED)\b|\[STRM\]|\[[0-9A-F]{8}\])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static bool IsSceneFilenameTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var t = title.Trim();
        if (System.Text.RegularExpressions.Regex.IsMatch(
                t,
                @"^[^\s]+\.S\d{1,2}E\d{1,3}\.[^\s]+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            return true;
        }

        var hasEpisodeCode = System.Text.RegularExpressions.Regex.IsMatch(
            t,
            @"\bS\d{1,2}E\d{1,3}\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var hasFansubPrefix = System.Text.RegularExpressions.Regex.IsMatch(
            t,
            @"^\[[^\]]{2,25}\]\s+.+\s-\s*(?:S?\d{1,2}E\d{1,3}|\d{1,3})\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var releaseTokenCount = ReleaseTokenRx.Matches(t).Count;

        if ((hasEpisodeCode || hasFansubPrefix) && releaseTokenCount >= 1)
        {
            return true;
        }

        return releaseTokenCount >= 2;
    }

    internal static string BuildEpisodeNfo(
        string title,
        string showTitle,
        int seasonNumber,
        int episodeNumber,
        string? plot,
        string? thumbUrl,
        string lang = "jpn",
        bool hasSubtitles = true,
        int? introStart = null,
        int? introEnd = null,
        int? outroStart = null,
        int? outroEnd = null,
        string? mangaChapters = null,
        double? rating = null,
        string? aired = null)
    {
        var streamDetails = new XElement("streamdetails",
            new XElement("video",
                new XElement("codec", "h264"),
                new XElement("width", "1920"),
                new XElement("height", "1080"),
                new XElement("aspect", "16:9")),
            new XElement("audio",
                new XElement("codec", "aac"),
                new XElement("language", lang),
                new XElement("channels", "2")));

        if (hasSubtitles)
        {
            streamDetails.Add(new XElement("subtitle",
                new XElement("language", "eng"),
                new XElement("forced", "true")));
        }

        var isGenericTitle = IsGenericOrBrokenEpisodeTitle(title, showTitle);
        var hasValidPlot = IsValidPlot(plot);
        var elements = new List<object>();
        if (!isGenericTitle)
        {
            elements.Add(new XElement("title", title));
            elements.Add(new XElement("originaltitle", title));
        }

        elements.Add(new XElement("showtitle", showTitle));
        elements.Add(new XElement("season", seasonNumber));
        elements.Add(new XElement("episode", episodeNumber));
        elements.Add(new XElement("plot", hasValidPlot ? plot! : string.Empty));
        elements.Add(new XElement("lockdata", "false"));

        if (!string.IsNullOrWhiteSpace(mangaChapters))
        {
            elements.Add(new XElement("tag", $"Manga Chapters: {mangaChapters}"));
        }

        if (!string.IsNullOrWhiteSpace(aired))
        {
            elements.Add(new XElement("aired", aired));
        }

        if (rating.HasValue && rating.Value > 0)
        {
            elements.Add(new XElement("ratings",
                new XElement("rating",
                    new XAttribute("name", "imdb"),
                    new XAttribute("max", "10"),
                    new XAttribute("default", "true"),
                    new XElement("value", rating.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)),
                    new XElement("votes", "0"))));
        }

        if (IsValidImageUrl(thumbUrl))
        {
            elements.Add(new XElement("thumb", thumbUrl));
        }

        if (introStart.HasValue && introEnd.HasValue)
        {
            elements.Add(new XElement("intro",
                new XElement("start", introStart.Value),
                new XElement("end", introEnd.Value)));
        }

        if (outroStart.HasValue && outroEnd.HasValue)
        {
            elements.Add(new XElement("outro",
                new XElement("start", outroStart.Value),
                new XElement("end", outroEnd.Value)));
        }

        elements.Add(new XElement("fileinfo", streamDetails));

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("episodedetails", elements));

        return doc.Declaration + Environment.NewLine + doc;
    }

    internal static string BuildSeasonNfo(string title, int seasonNumber, string? plot = null, bool lockData = false)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("season",
                new XElement("title", title),
                new XElement("seasonnumber", seasonNumber),
                new XElement("plot", plot ?? string.Empty),
                new XElement("lockdata", lockData ? "true" : "false")));
        return doc.Declaration + Environment.NewLine + doc;
    }

    internal static bool IsValidImageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (url.Contains("archive.org/download/") ||
            url.Contains("onepace.net/images/"))
        {
            return false;
        }

        return true;
    }
}
