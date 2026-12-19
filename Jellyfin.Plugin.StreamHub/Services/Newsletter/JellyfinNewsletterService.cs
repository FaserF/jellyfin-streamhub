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

/// <summary>
/// Built-in Jellyfin newsletter service replacing the external jellyfin-newsletter container.
/// Supports Emby vs Jellyfin source tagging, YouTube/Anime filtering, franchise grouping, and German formatting.
/// </summary>
public sealed class JellyfinNewsletterService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<JellyfinNewsletterService> _logger;
    private readonly NewsletterAiPersonalizer _aiPersonalizer;
    private readonly IUserManager? _userManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinNewsletterService"/> class.
    /// </summary>
    public JellyfinNewsletterService(
        ILibraryManager libraryManager,
        IHttpClientFactory httpClientFactory,
        ILogger<JellyfinNewsletterService> logger,
        IUserManager? userManager = null,
        IUserDataManager? userDataManager = null,
        UserTasteProfileService? tasteService = null,
        OmniRouteChatClient? chatClient = null)
    {
        _libraryManager = libraryManager;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _userManager = userManager;
        _aiPersonalizer = new NewsletterAiPersonalizer(
            libraryManager,
            userManager,
            userDataManager,
            tasteService,
            chatClient,
            httpClientFactory,
            logger);
    }

    /// <summary>
    /// Collects newly added movies/series and builds the newsletter preview without sending.
    /// </summary>
    public async Task<(string Subject, string Html, int MovieCount, int SeriesCount, DateTime PeriodStartUtc, DateTime PeriodEndUtc)> PreviewNewsletterAsync(
        PluginConfiguration config,
        int? observedDaysOverride = null,
        DateTime? sinceUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tmdbCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var (cutoffUtc, nowUtc, movies, series, subject, html, jfUrl) = await PrepareNewsletterAsync(config, observedDaysOverride, sinceUtcOverride, tmdbCache, cancellationToken).ConfigureAwait(false);
        if (config.NewsletterEnableAiPersonalization && (movies.Count > 0 || series.Count > 0))
        {
            var previewUser = _userManager?.GetUsers().FirstOrDefault();
            if (previewUser != null)
            {
                var (pMovies, pSeries, recs) = await _aiPersonalizer.PersonalizeAsync(
                    previewUser,
                    movies,
                    series,
                    config,
                    jfUrl,
                    (item, isMovie, ct) => ResolvePosterUrlAsync(item, isMovie, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, ct),
                    cancellationToken).ConfigureAwait(false);
                var (finalMovies, finalSeries) = await EnrichDisplayedPostersAsync(pMovies, pSeries, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
                html = NewsletterHtmlBuilder.BuildHtml(finalMovies, finalSeries, cutoffUtc, nowUtc, jfUrl, config.NewsletterMaxDisplayedItems, config, recs, previewUser.Username);
            }
        }

        return (subject, html, movies.Count, series.Count, cutoffUtc, nowUtc);
    }

    /// <summary>
    /// Collects newly added movies/series and sends the newsletter email via SMTP or Microsoft Graph.
    /// </summary>
    public async Task<(bool Sent, int MovieCount, int SeriesCount, string Message)> SendNewsletterAsync(
        PluginConfiguration config,
        string? recipientOverride = null,
        int? observedDaysOverride = null,
        bool updateLastSent = true,
        CancellationToken cancellationToken = default,
        DateTime? sinceUtcOverride = null)
    {
        _logger.LogInformation("Newsletter run started (recipientOverride={Recipient}, daysOverride={Days}, sinceOverride={Since:O}).",
            recipientOverride ?? "(configured)", observedDaysOverride, sinceUtcOverride);
        var tmdbCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var (cutoffUtc, nowUtc, movies, series, subject, html, jfUrl) = await PrepareNewsletterAsync(config, observedDaysOverride, sinceUtcOverride, tmdbCache, cancellationToken).ConfigureAwait(false);
        if (movies.Count == 0 && series.Count == 0)
        {
            return (false, 0, 0, "No new non-excluded movies or series found in the observed period.");
        }

        Dictionary<string, SeerrRecipientInfo>? seerrMap = null;
        if (config.NewsletterEnableAiPersonalization || config.NewsletterAutoFetchSeerrRecipients)
        {
            seerrMap = await _aiPersonalizer.FetchSeerrUserMapAsync(config, cancellationToken).ConfigureAwait(false);
        }

        var recipients = !string.IsNullOrWhiteSpace(recipientOverride)
            ? SplitCsv(recipientOverride)
            : SplitCsv(config.NewsletterRecipients);
        if (string.IsNullOrWhiteSpace(recipientOverride) && config.NewsletterAutoFetchSeerrRecipients && seerrMap != null)
        {
            var merged = new HashSet<string>(recipients, StringComparer.OrdinalIgnoreCase);
            foreach (var email in seerrMap.Keys)
            {
                merged.Add(email);
            }

            recipients = merged.ToList();
        }

        if (recipients.Count == 0)
        {
            return (false, movies.Count, series.Count, "No newsletter recipients configured.");
        }

        if (config.NewsletterEnableAiPersonalization)
        {
            var effectiveMap = seerrMap ?? new Dictionary<string, SeerrRecipientInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var recipient in recipients)
            {
                var jfUser = _aiPersonalizer.ResolveJellyfinUser(recipient, effectiveMap);
                var recipientHtml = html;
                if (jfUser != null)
                {
                    var (pMovies, pSeries, recs) = await _aiPersonalizer.PersonalizeAsync(
                        jfUser,
                        movies,
                        series,
                        config,
                        jfUrl,
                        (item, isMovie, ct) => ResolvePosterUrlAsync(item, isMovie, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, ct),
                        cancellationToken).ConfigureAwait(false);
                    var (finalMovies, finalSeries) = await EnrichDisplayedPostersAsync(pMovies, pSeries, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
                    recipientHtml = NewsletterHtmlBuilder.BuildHtml(finalMovies, finalSeries, cutoffUtc, nowUtc, jfUrl, config.NewsletterMaxDisplayedItems, config, recs, jfUser.Username);
                }

                await SendEmailAsync(config, new[] { recipient }, subject, recipientHtml, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await SendEmailAsync(config, recipients, subject, html, cancellationToken).ConfigureAwait(false);
        }

        if (updateLastSent && string.IsNullOrWhiteSpace(recipientOverride) && Plugin.Instance != null)
        {
            Plugin.Instance.Configuration.NewsletterLastSentUtc = nowUtc;
            Plugin.Instance.SaveConfiguration();
        }

        _logger.LogInformation("Newsletter sent to {Count} recipient(s): {Movies} movies, {Series} series (AI personalized={Ai}).",
            recipients.Count, movies.Count, series.Count, config.NewsletterEnableAiPersonalization);
        return (true, movies.Count, series.Count, $"Newsletter sent to {string.Join(", ", recipients)} ({movies.Count} movies, {series.Count} series).");
    }

    private async Task<(DateTime CutoffUtc, DateTime NowUtc, List<NewsletterEntry> Movies, List<NewsletterEntry> Series, string Subject, string Html, string? JellyfinUrl)> PrepareNewsletterAsync(
        PluginConfiguration config,
        int? observedDaysOverride,
        DateTime? sinceUtcOverride,
        Dictionary<string, string?> tmdbCache,
        CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var nowUtc = DateTime.UtcNow;
        var days = observedDaysOverride is > 0 ? observedDaysOverride.Value : Math.Max(1, config.NewsletterObservedDays);
        var cutoffUtc = sinceUtcOverride.HasValue
            ? sinceUtcOverride.Value.ToUniversalTime()
            : observedDaysOverride is > 0
                ? nowUtc.AddDays(-days)
                : (config.NewsletterLastSentUtc ?? nowUtc.AddDays(-days));

        var excludedLibraries = SplitCsv(config.NewsletterExcludedLibraries);
        var excludedPaths = SplitCsv(config.NewsletterExcludedPaths);
        var excludedGenres = SplitCsv(config.NewsletterExcludedGenres);
        var jfUrl = !string.IsNullOrWhiteSpace(config.NewsletterJellyfinUrl)
            ? config.NewsletterJellyfinUrl.TrimEnd('/')
            : config.PublicServerUrl?.TrimEnd('/');

        var (folderMap, locationPrefixes) = BuildCollectionFolderMap();
        var movies = CollectMoviesLocal(cutoffUtc, config, folderMap, locationPrefixes, excludedLibraries, excludedPaths, excludedGenres, jfUrl);
        var series = CollectSeriesLocal(cutoffUtc, config, folderMap, locationPrefixes, excludedLibraries, excludedPaths, excludedGenres, jfUrl);
        _logger.LogInformation("Newsletter collected {Movies} movies and {Series} series since {Cutoff:O} in {ElapsedMs}ms.",
            movies.Count, series.Count, cutoffUtc, sw.ElapsedMilliseconds);

        var (enrichedMovies, enrichedSeries) = await EnrichDisplayedPostersAsync(movies, series, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
        var html = NewsletterHtmlBuilder.BuildHtml(enrichedMovies, enrichedSeries, cutoffUtc, nowUtc, jfUrl, config.NewsletterMaxDisplayedItems, config);
        var mJf = movies.Count(m => string.Equals(m.Source, "Jellyfin", StringComparison.OrdinalIgnoreCase));
        var mEm = movies.Count(m => string.Equals(m.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        var sJf = series.Count(s => string.Equals(s.Source, "Jellyfin", StringComparison.OrdinalIgnoreCase));
        var sEm = series.Count(s => string.Equals(s.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        var subject = NewsletterHtmlBuilder.BuildSubject(config, movies.Count, series.Count, mJf, mEm, sJf, sEm, cutoffUtc, nowUtc);
        return (cutoffUtc, nowUtc, movies, series, subject, html, jfUrl);
    }

    private List<NewsletterEntry> CollectMoviesLocal(
        DateTime cutoffUtc,
        PluginConfiguration config,
        IReadOnlyDictionary<Guid, string> folderMap,
        IReadOnlyList<(string Prefix, string Name)> locationPrefixes,
        IReadOnlyList<string> excludedLibraries,
        IReadOnlyList<string> excludedPaths,
        IReadOnlyList<string> excludedGenres,
        string? jfUrl)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie },
            Recursive = true,
            IsVirtualItem = false,
            MinDateCreated = cutoffUtc,
            DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
        }).OfType<Movie>();

        var result = new List<NewsletterEntry>();
        foreach (var movie in items)
        {
            var added = movie.DateCreated.ToUniversalTime();
            if (added < cutoffUtc)
            {
                continue;
            }

            var folderName = ResolveFolderName(movie, folderMap, locationPrefixes);
            var sourceLabel = ResolveSourceLabel(movie, folderName);
            if (IsExcluded(movie, folderName, sourceLabel, config, excludedLibraries, excludedPaths, excludedGenres))
            {
                continue;
            }

            var posterUrl = ResolveLocalPosterUrl(movie, jfUrl);
            result.Add(new NewsletterEntry(
                movie.Id.ToString("N"),
                movie.Name ?? "Unbekannter Film",
                sourceLabel,
                movie.ProductionYear,
                movie.CommunityRating,
                added,
                movie.Overview ?? string.Empty,
                posterUrl,
                BuildItemUrl(jfUrl, movie.Id),
                movie.CollectionName,
                null,
                BuildExternalInfoUrl(movie, isMovie: true),
                movie.Genres));
        }

        return result;
    }

    internal static string? BuildExternalInfoUrl(BaseItem item, bool isMovie)
    {
        if (item.ProviderIds != null)
        {
            if (item.ProviderIds.TryGetValue("Imdb", out var imdbId) && !string.IsNullOrWhiteSpace(imdbId))
            {
                var cleanImdb = imdbId.Trim();
                if (!cleanImdb.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                {
                    cleanImdb = "tt" + cleanImdb;
                }

                return $"https://www.imdb.com/title/{Uri.EscapeDataString(cleanImdb)}/";
            }

            if (item.ProviderIds.TryGetValue("Tmdb", out var tmdbId) && !string.IsNullOrWhiteSpace(tmdbId))
            {
                return $"https://www.themoviedb.org/{(isMovie ? "movie" : "tv")}/{Uri.EscapeDataString(tmdbId.Trim())}";
            }

            if (!isMovie && item.ProviderIds.TryGetValue("Tvdb", out var tvdbId) && !string.IsNullOrWhiteSpace(tvdbId))
            {
                return $"https://thetvdb.com/dereferrer/series/{Uri.EscapeDataString(tvdbId.Trim())}";
            }
        }

        if (!string.IsNullOrWhiteSpace(item.Name))
        {
            return $"https://www.themoviedb.org/search?query={Uri.EscapeDataString(item.Name.Trim())}";
        }

        return null;
    }

    private List<NewsletterEntry> CollectSeriesLocal(
        DateTime cutoffUtc,
        PluginConfiguration config,
        IReadOnlyDictionary<Guid, string> folderMap,
        IReadOnlyList<(string Prefix, string Name)> locationPrefixes,
        IReadOnlyList<string> excludedLibraries,
        IReadOnlyList<string> excludedPaths,
        IReadOnlyList<string> excludedGenres,
        string? jfUrl)
    {
        var recentSeries = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Series },
            Recursive = true,
            IsVirtualItem = false,
            MinDateLastSaved = cutoffUtc,
            DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
        }).OfType<Series>();

        var seriesMap = new Dictionary<Guid, (Series Show, DateTime AddedUtc)>();
        foreach (var show in recentSeries)
        {
            var created = show.DateCreated.ToUniversalTime();
            var saved = show.DateLastSaved.ToUniversalTime();
            var effectiveAdded = created >= cutoffUtc ? created : saved;
            seriesMap[show.Id] = (show, effectiveAdded);
        }

        var result = new List<NewsletterEntry>();
        foreach (var (show, added) in seriesMap.Values)
        {
            if (added < cutoffUtc)
            {
                continue;
            }

            var folderName = ResolveFolderName(show, folderMap, locationPrefixes);
            var sourceLabel = ResolveSourceLabel(show, folderName);
            if (IsExcluded(show, folderName, sourceLabel, config, excludedLibraries, excludedPaths, excludedGenres))
            {
                continue;
            }

            var posterUrl = ResolveLocalPosterUrl(show, jfUrl);
            result.Add(new NewsletterEntry(
                show.Id.ToString("N"),
                show.Name ?? "Unbekannte Serie",
                sourceLabel,
                show.ProductionYear,
                show.CommunityRating,
                added,
                show.Overview ?? string.Empty,
                posterUrl,
                BuildItemUrl(jfUrl, show.Id),
                null,
                null,
                BuildExternalInfoUrl(show, isMovie: false),
                show.Genres));
        }

        return result;
    }

    private (Dictionary<Guid, string> FolderMap, List<(string Prefix, string Name)> LocationPrefixes) BuildCollectionFolderMap()
    {
        var map = new Dictionary<Guid, string>();
        var prefixes = new List<(string Prefix, string Name)>();
        foreach (var vf in _libraryManager.GetVirtualFolders())
        {
            if (string.IsNullOrWhiteSpace(vf.Name))
            {
                continue;
            }

            if (vf.Locations != null)
            {
                foreach (var loc in vf.Locations)
                {
                    if (!string.IsNullOrWhiteSpace(loc))
                    {
                        var norm = loc.Replace('\\', '/').TrimEnd('/') + "/";
                        prefixes.Add((norm, vf.Name));
                    }
                }
            }

            if (Guid.TryParse(vf.ItemId, out var vfId))
            {
                map[vfId] = vf.Name;
                if (_libraryManager.GetItemById(vfId) is CollectionFolder cf)
                {
                    foreach (var pid in cf.PhysicalFolderIds)
                    {
                        map[pid] = vf.Name;
                    }
                }
            }
        }

        prefixes.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
        return (map, prefixes);
    }

    private static string ResolveFolderName(
        BaseItem item,
        IReadOnlyDictionary<Guid, string> folderMap,
        IReadOnlyList<(string Prefix, string Name)> locationPrefixes)
    {
        if (folderMap.TryGetValue(item.ParentId, out var pName))
        {
            return pName;
        }

        if (!string.IsNullOrWhiteSpace(item.Path))
        {
            var normPath = item.Path.Replace('\\', '/');
            foreach (var (prefix, name) in locationPrefixes)
            {
                if (normPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
        }

        var top = item.GetTopParent();
        if (top != null && folderMap.TryGetValue(top.Id, out var topName))
        {
            return topName;
        }

        return string.Empty;
    }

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

    private async Task SendEmailAsync(
        PluginConfiguration config,
        IReadOnlyList<string> recipients,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken)
    {
        var mode = (config.NewsletterEmailTransport ?? "auto").Trim().ToLowerInvariant();
        var hasGraph = !string.IsNullOrWhiteSpace(config.NewsletterGraphTenantId) &&
                       !string.IsNullOrWhiteSpace(config.NewsletterGraphClientId) &&
                       !string.IsNullOrWhiteSpace(config.NewsletterGraphClientSecret) &&
                       !string.IsNullOrWhiteSpace(config.NewsletterGraphSenderUpn);

        if (mode == "graph")
        {
            await SendGraphAsync(config, recipients, subject, htmlBody, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await SendSmtpAsync(config, recipients, subject, htmlBody, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (mode == "auto" && hasGraph && ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "SMTP delivery failed; falling back to Microsoft Graph Mail.Send.");
            await SendGraphAsync(config, recipients, subject, htmlBody, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendGraphAsync(
        PluginConfiguration config,
        IReadOnlyList<string> recipients,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient();
        var tokenUrl = $"https://login.microsoftonline.com/{Uri.EscapeDataString(config.NewsletterGraphTenantId.Trim())}/oauth2/v2.0/token";
        using var tokenForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = config.NewsletterGraphClientId.Trim(),
            ["client_secret"] = config.NewsletterGraphClientSecret.Trim(),
            ["scope"] = "https://graph.microsoft.com/.default",
            ["grant_type"] = "client_credentials"
        });
        using var tokenResp = await client.PostAsync(tokenUrl, tokenForm, cancellationToken).ConfigureAwait(false);
        tokenResp.EnsureSuccessStatusCode();
        using var tokenDoc = JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString();

        var mailUrl = $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(config.NewsletterGraphSenderUpn.Trim())}/sendMail";
        var payload = new
        {
            message = new
            {
                subject,
                body = new { contentType = "HTML", content = htmlBody },
                toRecipients = recipients.Select(r => new { emailAddress = new { address = r } }).ToArray()
            },
            saveToSentItems = false
        };
        using var mailReq = new HttpRequestMessage(HttpMethod.Post, mailUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        mailReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var mailResp = await client.SendAsync(mailReq, cancellationToken).ConfigureAwait(false);
        mailResp.EnsureSuccessStatusCode();
    }

    private static async Task SendSmtpAsync(
        PluginConfiguration config,
        IReadOnlyList<string> recipients,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(string.IsNullOrWhiteSpace(config.NewsletterSenderEmail) ? "hermes@fabiseitz.de" : config.NewsletterSenderEmail),
            Subject = subject,
            SubjectEncoding = Encoding.UTF8,
            Body = htmlBody,
            BodyEncoding = Encoding.UTF8,
            HeadersEncoding = Encoding.UTF8,
            IsBodyHtml = true
        };
        foreach (var r in recipients)
        {
            message.To.Add(r);
        }

        using var client = new SmtpClient(config.NewsletterSmtpHost, config.NewsletterSmtpPort > 0 ? config.NewsletterSmtpPort : 25)
        {
            EnableSsl = config.NewsletterSmtpUseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Timeout = 15000
        };
        if (!string.IsNullOrWhiteSpace(config.NewsletterSmtpUser))
        {
            client.Credentials = new NetworkCredential(config.NewsletterSmtpUser, config.NewsletterSmtpPass);
        }

        using var smtpCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        smtpCts.CancelAfter(TimeSpan.FromSeconds(15));
        await client.SendMailAsync(message, smtpCts.Token).ConfigureAwait(false);
    }

    private static string? BuildItemUrl(string? jfUrl, Guid id) =>
        string.IsNullOrWhiteSpace(jfUrl) ? null : $"{jfUrl}/web/#/details?id={id:N}";

    private async Task<string?> ResolvePosterUrlAsync(
        BaseItem item,
        bool isMovie,
        string? jfUrl,
        string? tmdbApiKey,
        Dictionary<string, string?> tmdbCache,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(jfUrl))
        {
            if (item.HasImage(MediaBrowser.Model.Entities.ImageType.Primary))
            {
                return $"{jfUrl}/Items/{item.Id:N}/Images/Primary?maxWidth=300&quality=90";
            }

            if (item.HasImage(MediaBrowser.Model.Entities.ImageType.Thumb))
            {
                return $"{jfUrl}/Items/{item.Id:N}/Images/Thumb?maxWidth=300&quality=90";
            }

            if (item.HasImage(MediaBrowser.Model.Entities.ImageType.Backdrop))
            {
                return $"{jfUrl}/Items/{item.Id:N}/Images/Backdrop?maxWidth=300&quality=90";
            }

            if (item is Series)
            {
                var children = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    ParentId = item.Id,
                    Recursive = true,
                    IncludeItemTypes = new[] { BaseItemKind.Season, BaseItemKind.Episode },
                    Limit = 8,
                    DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
                });
                var withImg = children.FirstOrDefault(c => c.HasImage(MediaBrowser.Model.Entities.ImageType.Primary));
                if (withImg != null)
                {
                    return $"{jfUrl}/Items/{withImg.Id:N}/Images/Primary?maxWidth=300&quality=90";
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(tmdbApiKey))
        {
            var kind = isMovie ? "movie" : "tv";
            var tmdbId = item.ProviderIds != null && item.ProviderIds.TryGetValue("Tmdb", out var rawTmdb) ? rawTmdb?.Trim() : null;
            var tvdbId = !isMovie && item.ProviderIds != null && item.ProviderIds.TryGetValue("Tvdb", out var rawTvdb) ? rawTvdb?.Trim() : null;
            var cacheKey = !string.IsNullOrWhiteSpace(tmdbId)
                ? $"{kind}:{tmdbId}"
                : !string.IsNullOrWhiteSpace(tvdbId)
                    ? $"tvdb:{tvdbId}"
                    : $"search:{kind}:{item.Name}:{item.ProductionYear}";

            if (tmdbCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            string? resolved = null;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                var client = _httpClientFactory.CreateClient();
                var keyEnc = Uri.EscapeDataString(tmdbApiKey.Trim());

                if (!string.IsNullOrWhiteSpace(tmdbId))
                {
                    var url = $"https://api.themoviedb.org/3/{kind}/{Uri.EscapeDataString(tmdbId)}?api_key={keyEnc}";
                    resolved = await FetchTmdbPosterPathAsync(client, url, cts.Token).ConfigureAwait(false);
                }

                if (string.IsNullOrWhiteSpace(resolved) && !string.IsNullOrWhiteSpace(tvdbId))
                {
                    var findUrl = $"https://api.themoviedb.org/3/find/{Uri.EscapeDataString(tvdbId)}?api_key={keyEnc}&external_source=tvdb_id";
                    resolved = await FetchTmdbFindPosterPathAsync(client, findUrl, cts.Token).ConfigureAwait(false);
                }

                if (string.IsNullOrWhiteSpace(resolved) && !string.IsNullOrWhiteSpace(item.Name))
                {
                    var cleanName = item.Name.Split('(')[0].Trim();
                    var yearParam = item.ProductionYear is > 1900
                        ? (isMovie ? $"&year={item.ProductionYear.Value}" : $"&first_air_date_year={item.ProductionYear.Value}")
                        : string.Empty;
                    var searchUrl = $"https://api.themoviedb.org/3/search/{kind}?api_key={keyEnc}&query={Uri.EscapeDataString(cleanName)}{yearParam}";
                    resolved = await FetchTmdbSearchPosterPathAsync(client, searchUrl, cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Newsletter TMDB poster lookup failed for {Title} ({CacheKey})", item.Name, cacheKey);
            }

            tmdbCache[cacheKey] = resolved;
            return resolved;
        }

        return null;
    }

    private static async Task<string?> FetchTmdbPosterPathAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.TryGetProperty("poster_path", out var pp) && pp.ValueKind == JsonValueKind.String)
        {
            var path = pp.GetString();
            return !string.IsNullOrWhiteSpace(path) ? $"https://image.tmdb.org/t/p/w300{path}" : null;
        }

        return null;
    }

    private static async Task<string?> FetchTmdbFindPosterPathAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.TryGetProperty("tv_results", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
        {
            if (arr[0].TryGetProperty("poster_path", out var pp) && pp.ValueKind == JsonValueKind.String)
            {
                var path = pp.GetString();
                return !string.IsNullOrWhiteSpace(path) ? $"https://image.tmdb.org/t/p/w300{path}" : null;
            }
        }

        return null;
    }

    private static async Task<string?> FetchTmdbSearchPosterPathAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                if (el.TryGetProperty("poster_path", out var pp) && pp.ValueKind == JsonValueKind.String)
                {
                    var path = pp.GetString();
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return $"https://image.tmdb.org/t/p/w300{path}";
                    }
                }
            }
        }

        return null;
    }

    private string? ResolveLocalPosterUrl(BaseItem item, string? jfUrl)
    {
        if (string.IsNullOrWhiteSpace(jfUrl))
        {
            return null;
        }

        if (item.HasImage(MediaBrowser.Model.Entities.ImageType.Primary))
        {
            return $"{jfUrl}/Items/{item.Id:N}/Images/Primary?maxWidth=300&quality=90";
        }

        if (item.HasImage(MediaBrowser.Model.Entities.ImageType.Thumb))
        {
            return $"{jfUrl}/Items/{item.Id:N}/Images/Thumb?maxWidth=300&quality=90";
        }

        if (item.HasImage(MediaBrowser.Model.Entities.ImageType.Backdrop))
        {
            return $"{jfUrl}/Items/{item.Id:N}/Images/Backdrop?maxWidth=300&quality=90";
        }

        return null;
    }

    private async Task<(List<NewsletterEntry> Movies, List<NewsletterEntry> Series)> EnrichDisplayedPostersAsync(
        List<NewsletterEntry> movies,
        List<NewsletterEntry> series,
        string? jfUrl,
        PluginConfiguration config,
        Dictionary<string, string?> tmdbCache,
        CancellationToken cancellationToken)
    {
        var maxDisplayed = config.NewsletterMaxDisplayedItems > 0 ? config.NewsletterMaxDisplayedItems : 12;
        var sortMode = config.NewsletterHighlightSortMode ?? "rating_newest";
        var sortByAiMatch = config.NewsletterEnableAiPersonalization && config.NewsletterAiSortByMatch;

        var groupedMovies = NewsletterHtmlBuilder.GroupMovieFranchises(movies);
        var selectedMovieIds = NewsletterHtmlBuilder.SelectHighlights(groupedMovies, maxDisplayed, sortMode, sortByAiMatch)
            .Select(m => m.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedSeriesIds = NewsletterHtmlBuilder.SelectHighlights(series, maxDisplayed, sortMode, sortByAiMatch)
            .Select(s => s.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var outMovies = new List<NewsletterEntry>(movies.Count);
        var outSeries = new List<NewsletterEntry>(series.Count);

        foreach (var entry in movies)
        {
            var cur = entry;
            if (selectedMovieIds.Contains(cur.Id) && string.IsNullOrWhiteSpace(cur.PosterUrl) && Guid.TryParse(cur.Id, out var id))
            {
                var item = _libraryManager.GetItemById(id);
                if (item != null)
                {
                    var poster = await ResolvePosterUrlAsync(item, isMovie: true, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, cancellationToken).ConfigureAwait(false);
                    cur = cur with { PosterUrl = poster };
                }
            }

            outMovies.Add(cur);
        }

        foreach (var entry in series)
        {
            var cur = entry;
            if (selectedSeriesIds.Contains(cur.Id) && string.IsNullOrWhiteSpace(cur.PosterUrl) && Guid.TryParse(cur.Id, out var id))
            {
                var item = _libraryManager.GetItemById(id);
                if (item != null)
                {
                    var poster = await ResolvePosterUrlAsync(item, isMovie: false, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, cancellationToken).ConfigureAwait(false);
                    cur = cur with { PosterUrl = poster };
                }
            }

            outSeries.Add(cur);
        }

        return (outMovies, outSeries);
    }

    private static List<string> SplitCsv(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
