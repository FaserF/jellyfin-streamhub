using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

public sealed partial class JellyfinNewsletterService
{
    private static readonly System.Text.RegularExpressions.Regex ProfilePathRegex = new(
        @"(?:/|\\)profiles(?:/|\\)([^/\\]+)(?:/|\\)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex StreamSubfolderRegex = new(
        @"(?:/|\\)streams(?:/|\\)([^/\\]+)(?:/|\\)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex LibraryParenSourceRegex = new(
        @"\(([^()]+)\)\s*$",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string ResolveSourceLabel(BaseItem item, string folderName)
    {
        var path = (item.Path ?? string.Empty).Replace('\\', '/');

        // 0. Prefer explicit "Remote Source: <Name>" tag on item or sidecar NFO (survives merging into main Filme/Serien libraries).
        if (item.Tags != null)
        {
            foreach (var tag in item.Tags)
            {
                if (!string.IsNullOrWhiteSpace(tag) &&
                    tag.StartsWith("Remote Source:", StringComparison.OrdinalIgnoreCase))
                {
                    var label = tag["Remote Source:".Length..].Trim();
                    if (!string.IsNullOrWhiteSpace(label))
                    {
                        return label;
                    }
                }
            }
        }

        var nfoSource = ReadRemoteSourceFromNfo(path, item is Movie);
        if (!string.IsNullOrWhiteSpace(nfoSource))
        {
            return nfoSource;
        }

        // 1. Auto-detect federated profile directory: .../profiles/<slug>/...
        var profileMatch = ProfilePathRegex.Match(path);
        if (profileMatch.Success)
        {
            return FormatSlugLabel(profileMatch.Groups[1].Value);
        }

        // 2. Auto-detect dedicated library naming convention: "Movies (Source Name)" / "Serien (Source Name)"
        if (!string.IsNullOrWhiteSpace(folderName))
        {
            var parenMatch = LibraryParenSourceRegex.Match(folderName.Trim());
            if (parenMatch.Success)
            {
                return parenMatch.Groups[1].Value.Trim();
            }
        }

        // 3. Auto-detect StreamHub sub-provider folder: .../streams/<provider>/...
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

        // 4. Auto-detect generic federated /emby or AnimeKai root or tags/tags in merged libraries
        if (folderName.Contains("Emby", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/emby/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("[EmbyMovie-", StringComparison.OrdinalIgnoreCase) ||
            (item.Tags?.Any(t => string.Equals(t, "Emby-Federated", StringComparison.OrdinalIgnoreCase)) == true))
        {
            return "Emby";
        }

        if (AnimeKaiNfoReader.IsAnimeKaiPath(path))
        {
            return "AnimeKai";
        }

        if (path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            try
            {
                var strmUrl = File.ReadAllText(path).Trim();
                if (strmUrl.Contains("/StreamHub/DirectStream/", StringComparison.OrdinalIgnoreCase) ||
                    strmUrl.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase))
                {
                    return "AnimeKai";
                }

                if (strmUrl.Contains("/emby/", StringComparison.OrdinalIgnoreCase) ||
                    strmUrl.Contains("/Emby/", StringComparison.OrdinalIgnoreCase))
                {
                    return "Emby";
                }
            }
            catch (IOException)
            {
                // Ignore transient mount error
            }
        }

        return "Local";
    }

    private static string? ReadRemoteSourceFromNfo(string itemPath, bool isMovie)
    {
        if (string.IsNullOrWhiteSpace(itemPath))
        {
            return null;
        }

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
            if (File.Exists(showNfo))
            {
                nfoPath = showNfo;
            }
        }

        if (string.IsNullOrWhiteSpace(nfoPath))
        {
            return null;
        }

        try
        {
            var doc = System.Xml.Linq.XDocument.Load(nfoPath);
            var tagVal = doc.Root?.Elements("tag")
                .Select(e => e.Value?.Trim())
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) &&
                                     v.StartsWith("Remote Source:", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(tagVal))
            {
                return tagVal["Remote Source:".Length..].Trim();
            }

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
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "Remote";
        }

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(cleaned.ToLowerInvariant());
    }

    private bool IsExcluded(
        BaseItem item,
        string folderName,
        string sourceLabel,
        PluginConfiguration config,
        IReadOnlyList<string> excludedLibraries,
        IReadOnlyList<string> excludedPaths,
        IReadOnlyList<string> excludedGenres)
    {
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
        if (excludedGenres.Any(g =>
                genres.Any(ig => ig.Contains(g, StringComparison.OrdinalIgnoreCase)) ||
                tags.Any(it => it.Contains(g, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        if (config.NewsletterExcludeAnime)
        {
            if (AnimeKaiNfoReader.IsAnimeKaiPath(path))
            {
                return true;
            }

            var isAnimation = genres.Any(g => string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase));
            if (isAnimation && string.Equals(item.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

}
