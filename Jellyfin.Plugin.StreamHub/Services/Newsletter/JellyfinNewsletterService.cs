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
public sealed partial class JellyfinNewsletterService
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

}
