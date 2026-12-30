using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Providers.Movies;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Newznab-compatible search indexer and synthetic NZB generator for Prowlarr, Sonarr, and Radarr.
/// </summary>
public partial class NewznabIndexerService
{
    private static readonly ConcurrentDictionary<string, string> ExternalTitleCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> ExternalYearCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, List<ConsumetSearchItem> Items)> SearchCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, ConsumetAnimeInfo Info)> InfoCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _httpClient;
    private readonly MovieTvConsumetClient? _movieTvClient;
    private readonly IMediathekViewApiClient? _mediathekClient;
    private readonly StreamRequestService? _requestService;
    private readonly AniListCatalog? _aniListCatalog;
    private readonly TmdbCatalog? _tmdbCatalog;
    private readonly SourceRegistry? _sourceRegistry;
    private readonly ILogger<NewznabIndexerService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="NewznabIndexerService"/> class.
    /// </summary>
    public NewznabIndexerService(
        HttpClient httpClient,
        ILogger<NewznabIndexerService> logger,
        MovieTvConsumetClient? movieTvClient = null,
        IMediathekViewApiClient? mediathekClient = null,
        StreamRequestService? requestService = null,
        AniListCatalog? aniListCatalog = null,
        TmdbCatalog? tmdbCatalog = null,
        SourceRegistry? sourceRegistry = null)
    {
        _httpClient = httpClient;
        _logger = logger;
        _movieTvClient = movieTvClient;
        _mediathekClient = mediathekClient;
        _requestService = requestService;
        _aniListCatalog = aniListCatalog;
        _tmdbCatalog = tmdbCatalog;
        _sourceRegistry = sourceRegistry;
    }

    /// <summary>
    /// Builds the Newznab capabilities XML (?t=caps).
    /// </summary>
    public string BuildCapsXml()
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("caps",
                new XElement("server",
                    new XAttribute("version", "1.0"),
                    new XAttribute("title", "StreamHub"),
                    new XAttribute("strapline", "StreamHub Multi-Platform Indexer (AnimeKai, Live-Action, Mediathek)")),
                new XElement("limits", new XAttribute("max", "100"), new XAttribute("default", "50")),
                new XElement("searching",
                    new XElement("search", new XAttribute("available", "yes"), new XAttribute("supportedParams", "q")),
                    new XElement("tv-search", new XAttribute("available", "yes"), new XAttribute("supportedParams", "q,tvdbid,imdbid,tmdbid,season,ep")),
                    new XElement("movie-search", new XAttribute("available", "yes"), new XAttribute("supportedParams", "q,imdbid,tmdbid"))),
                new XElement("categories",
                    new XElement("category", new XAttribute("id", "2000"), new XAttribute("name", "Movies"),
                        new XElement("subcat", new XAttribute("id", "2040"), new XAttribute("name", "Movies/HD"))),
                    new XElement("category", new XAttribute("id", "5000"), new XAttribute("name", "TV"),
                        new XElement("subcat", new XAttribute("id", "5040"), new XAttribute("name", "TV/HD")),
                        new XElement("subcat", new XAttribute("id", "5070"), new XAttribute("name", "TV/Anime"))))));

        return doc.Declaration + Environment.NewLine + doc;
    }

    /// <summary>
    /// Executes a Newznab search (?t=search|tvsearch|movie) across Consumet and fan-edit catalogs.
    /// </summary>
    public async Task<string> SearchAsync(
        string mode,
        string? query,
        string? tvdbId,
        string? imdbId,
        string? tmdbId,
        int? season,
        int? episode,
        string requestBaseUrl,
        string apiKey,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var resolvedQuery = query;
        if (string.IsNullOrWhiteSpace(resolvedQuery))
        {
            resolvedQuery = await ResolveTitleFromExternalIdAsync(tvdbId, imdbId, tmdbId, mode, config, cancellationToken).ConfigureAwait(false);
        }
        else if ((!string.IsNullOrWhiteSpace(tvdbId) || !string.IsNullOrWhiteSpace(imdbId) || !string.IsNullOrWhiteSpace(tmdbId))
                 && string.IsNullOrWhiteSpace(GetCachedExternalYear(tvdbId, imdbId, tmdbId)))
        {
            // Populate ExternalYearCache even when Sonarr/Radarr passes q=... alongside external IDs
            await ResolveTitleFromExternalIdAsync(tvdbId, imdbId, tmdbId, mode, config, cancellationToken).ConfigureAwait(false);
        }
        var resolvedYear = GetCachedExternalYear(tvdbId, imdbId, tmdbId);

        var items = new List<XElement>();
        var isMovie = string.Equals(mode, "movie", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(resolvedQuery))
        {
            // Blank RSS / indexer test query from Prowlarr, Sonarr, or Radarr:
            // return category-matching probe items so validation and RSS checks succeed without false grabs.
            var probeCategories = isMovie
                ? new[] { "2040" }
                : string.Equals(mode, "tvsearch", StringComparison.OrdinalIgnoreCase)
                    ? new[] { "5070" }
                    : new[] { "5070", "2040" };

            foreach (var cat in probeCategories)
            {
                var probeMovie = cat == "2040";
                var token = EncodeToken(new NzbPayloadToken(
                    "consumet",
                    config.ConsumetProvider,
                    "probe",
                    "AnimeKai Feed Probe",
                    "probe",
                    1,
                    1,
                    tmdbId,
                    tvdbId,
                    imdbId,
                    probeMovie));
                var releaseTitle = probeMovie
                    ? "[AnimeKai] AnimeKai Newznab Movie Feed Ready (2026) [1080p][WEB-DL][Dual-Audio][Multi-Sub]"
                    : "[AnimeKai] AnimeKai Newznab Anime Feed Ready - S01E01 [1080p][WEB-DL][Dual-Audio][Multi-Sub]";
                var downloadUrl = $"{requestBaseUrl.TrimEnd('/')}/AnimeKai/Newznab?t=get&id={Uri.EscapeDataString(token)}&apikey={Uri.EscapeDataString(apiKey)}";
                items.Add(BuildRssItem(releaseTitle, downloadUrl, token, cat, 1, 1, tvdbId, imdbId, tmdbId));
            }
        }
        else
        {
            // Prefer native zero-proxy Direct Anime (AniList) & Direct Movies/TV (TMDB) providers first.
            var directItems = await DirectArrHelper.SearchDirectNewznabItemsAsync(
                isMovie, resolvedQuery ?? string.Empty, tvdbId, imdbId, tmdbId, season, episode,
                requestBaseUrl, apiKey, config, _aniListCatalog, _tmdbCatalog, BuildRssItem, _logger, cancellationToken, _sourceRegistry).ConfigureAwait(false);
            items.AddRange(directItems);

            if (!config.PreferNativeDirectOverConsumet || directItems.Count == 0)
            {
            using var animeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            animeCts.CancelAfter(TimeSpan.FromSeconds(25));
            var animeTask = Task.Run(async () =>
            {
                if (string.IsNullOrWhiteSpace(config.ConsumetApiUrl) || string.IsNullOrWhiteSpace(resolvedQuery))
                {
                    return Array.Empty<(ConsumetSearchItem show, ConsumetAnimeInfo? info)>();
                }
                try
                {
                    var rawResults = await SearchConsumetAsync(resolvedQuery, config, animeCts.Token).ConfigureAwait(false);
                    var filteredRaw = rawResults
                        .Where(r => !StreamHubPolicyGate.IsExcluded(config, r.Title, r.Id, resolvedQuery))
                        .ToList();
                    var results = RankAndFilterConsumetResults(filteredRaw, resolvedQuery, season);
                    var infos = await Task.WhenAll(
                        results.Take(3).Select(async show =>
                        {
                            try
                            {
                                return (show, info: await FetchConsumetInfoAsync(show.Id, config, animeCts.Token).ConfigureAwait(false));
                            }
                            catch (Exception)
                            {
                                return (show, info: (ConsumetAnimeInfo?)null);
                            }
                        })
                    ).ConfigureAwait(false);
                    return infos;
                }
                catch (OperationCanceledException)
                {
                    return Array.Empty<(ConsumetSearchItem show, ConsumetAnimeInfo? info)>();
                }
            }, CancellationToken.None);

            var mtTask = Task.Run(async () =>
            {
                if (_movieTvClient == null || string.IsNullOrWhiteSpace(resolvedQuery) || !((isMovie && config.EnableMoviesProvider) || (!isMovie && config.EnableTvProvider)))
                {
                    return new List<(MovieSearchResult r, MovieMediaInfo? info)>();
                }

                using var mtCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                mtCts.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    var mtResults = await _movieTvClient.SearchAsync(config, resolvedQuery, cancellationToken: mtCts.Token).ConfigureAwait(false);
                    var filtered = mtResults
                        .Where(r => isMovie
                            ? !r.Type.Contains("TV", StringComparison.OrdinalIgnoreCase)
                            : r.Type.Contains("TV", StringComparison.OrdinalIgnoreCase))
                        .Take(3)
                        .ToList();
                    var mtInfos = await Task.WhenAll(
                        filtered.Select(async r => (r, info: await _movieTvClient.GetMediaInfoAsync(config, r.Id, r.Provider, mtCts.Token).ConfigureAwait(false)))
                    ).ConfigureAwait(false);
                    return mtInfos.ToList();
                }
                catch (OperationCanceledException)
                {
                    return new List<(MovieSearchResult r, MovieMediaInfo? info)>();
                }
            }, CancellationToken.None);

            await Task.WhenAll(animeTask, mtTask).ConfigureAwait(false);

            int? parsedResolvedYear = int.TryParse(resolvedYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry) ? ry : null;
            if (!StreamHubPolicyGate.ShouldBlockYear(config, parsedResolvedYear, isExplicitSeerrRequest: false))
            {
            foreach (var (show, info) in await animeTask.ConfigureAwait(false))
            {
                if (info?.Episodes == null || info.Episodes.Count == 0)
                {
                    continue;
                }

                var matchedEps = episode.HasValue
                    ? info.Episodes.Where(e => e.Number == episode.Value).ToList()
                    : info.Episodes.Take(isMovie ? 1 : 5).ToList();

                var category = isMovie ? "2040" : "5070";
                var sNum = season ?? 1;
                var hasDub = HasVerifiedDub(info);
                if (!isMovie && !episode.HasValue && info.Episodes.Count > 1)
                {
                    var packToken = EncodeToken(new NzbPayloadToken(
                        "consumet",
                        config.ConsumetProvider,
                        show.Id,
                        show.Title,
                        info.Episodes[0].Id,
                        sNum,
                        0,
                        tmdbId,
                        tvdbId,
                        imdbId,
                        false));
                    var packTitle = BuildConsumetReleaseTitle(show.Title, sNum, 0, isMovie: false, resolvedYear, hasDub, isPack: true);
                    var packUrl = $"{requestBaseUrl.TrimEnd('/')}/AnimeKai/Newznab?t=get&id={Uri.EscapeDataString(packToken)}&apikey={Uri.EscapeDataString(apiKey)}";
                    items.Add(BuildRssItem(packTitle, packUrl, packToken, category, sNum, 1, tvdbId, imdbId, tmdbId));
                }

                foreach (var ep in matchedEps)
                {
                    var token = EncodeToken(new NzbPayloadToken(
                        "consumet",
                        config.ConsumetProvider,
                        show.Id,
                        show.Title,
                        ep.Id,
                        sNum,
                        ep.Number,
                        tmdbId,
                        tvdbId,
                        imdbId,
                        isMovie));

                    var releaseTitle = BuildConsumetReleaseTitle(show.Title, sNum, ep.Number, isMovie, resolvedYear, hasDub);

                    var downloadUrl = $"{requestBaseUrl.TrimEnd('/')}/AnimeKai/Newznab?t=get&id={Uri.EscapeDataString(token)}&apikey={Uri.EscapeDataString(apiKey)}";
                    items.Add(BuildRssItem(releaseTitle, downloadUrl, token, category, sNum, ep.Number, tvdbId, imdbId, tmdbId));
                }
            }
            }

            foreach (var (r, info) in await mtTask.ConfigureAwait(false))
            {
                if (info?.Episodes == null || info.Episodes.Count == 0)
                {
                    continue;
                }

                var matchedEps = isMovie
                    ? info.Episodes.Take(1).ToList()
                    : info.Episodes.Where(e => (!season.HasValue || (e.Season ?? 1) == season.Value) && (!episode.HasValue || (e.Number ?? 1) == episode.Value)).Take(5).ToList();

                var cat = isMovie ? "2040" : "5040";
                foreach (var ep in matchedEps)
                {
                    var sNum = ep.Season ?? season ?? 1;
                    var epNum = ep.Number ?? episode ?? 1;
                    var token = EncodeToken(new NzbPayloadToken(
                        "moviestv",
                        r.Provider,
                        info.Id,
                        info.Title,
                        ep.Id,
                        sNum,
                        epNum,
                        tmdbId,
                        tvdbId,
                        imdbId,
                        isMovie));
                    var mtYear = ExtractYear(info.ReleaseDate ?? r.ReleaseDate) ?? resolvedYear;
                    int? parsedMtYear = int.TryParse(mtYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var my) ? my : null;
                    if (StreamHubPolicyGate.ShouldBlockYear(config, parsedMtYear, isExplicitSeerrRequest: false))
                    {
                        continue;
                    }
                    var releaseTitle = isMovie
                        ? $"[MovieTv] {FormatMovieTitleWithYear(SanitizeTitle(info.Title), mtYear)} [1080p][WEB-DL][English][Multi-Sub]"
                        : $"[MovieTv] {SanitizeTitle(info.Title)} - S{sNum:D2}E{epNum:D2} [1080p][WEB-DL][English][Multi-Sub]";
                    var downloadUrl = $"{requestBaseUrl.TrimEnd('/')}/AnimeKai/Newznab?t=get&id={Uri.EscapeDataString(token)}&apikey={Uri.EscapeDataString(apiKey)}";
                    items.Add(BuildRssItem(releaseTitle, downloadUrl, token, cat, sNum, epNum, tvdbId, imdbId, tmdbId));
                }
            }

            if (_mediathekClient != null && config.Mediathek.EnableMediathek && config.Mediathek.EnableMediathekNewznab)
            {
                try
                {
                    var medQuery = new ApiQueryDto
                    {
                        Queries = new System.Collections.ObjectModel.Collection<QueryFieldsDto>
                        {
                            new() { Fields = new System.Collections.ObjectModel.Collection<QueryFieldType> { QueryFieldType.Topic, QueryFieldType.Title }, Query = resolvedQuery ?? string.Empty }
                        },
                        SortBy = SortBy.Timestamp,
                        SortOrder = SortOrder.Desc,
                        Future = false,
                        Size = 5,
                        Offset = 0
                    };
                    var medRes = await _mediathekClient.SearchAsync(medQuery, cancellationToken).ConfigureAwait(false);
                    var medCat = isMovie ? "2040" : "5040";
                    foreach (var m in medRes.Results)
                    {
                        var videoUrls = m.VideoUrls?
                            .Where(v => !string.IsNullOrWhiteSpace(v.Url))
                            .OrderByDescending(v => (int)v.Quality)
                            .ToList();
                        if (videoUrls == null || videoUrls.Count == 0)
                        {
                            continue;
                        }

                        var langTag = DetectMediathekLanguageTag(m.Title, m.Description, m.Channel);
                        var sNum = season ?? 1;
                        var epNum = episode ?? 1;
                        foreach (var v in videoUrls)
                        {
                            var qTag = v.Quality switch
                            {
                                >= 3 => "1080p",
                                2 => "720p",
                                _ => "480p"
                            };
                            var token = EncodeToken(new NzbPayloadToken(
                                "mediathek",
                                m.Channel,
                                m.Id,
                                string.IsNullOrWhiteSpace(m.Topic) ? m.Title : m.Topic,
                                v.Url,
                                sNum,
                                epNum,
                                tmdbId,
                                tvdbId,
                                imdbId,
                                isMovie));
                            var releaseTitle = $"[StreamHub-Mediathek] {SanitizeTitle(m.Topic)} - {SanitizeTitle(m.Title)} [{m.Channel}][{qTag}][WEB-DL][{langTag}]";
                            var downloadUrl = $"{requestBaseUrl.TrimEnd('/')}/StreamHub/Newznab?t=get&id={Uri.EscapeDataString(token)}&apikey={Uri.EscapeDataString(apiKey)}";
                            items.Add(BuildRssItem(releaseTitle, downloadUrl, token, medCat, sNum, epNum, tvdbId, imdbId, tmdbId));
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Mediathek Newznab search failed for '{Query}'", LogSanitizer.Sanitize(resolvedQuery));
                }
            }
            // Do not call RememberUpcomingRequest on empty Newznab/Arr searches:
            // Sonarr/Radarr send thousands of per-episode/alias queries that bloat streamhub_pending_requests.json.
            }
        }

        XNamespace newznab = "http://www.newznab.com/DTD/2010/feeds/attributes/";
        var rss = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("rss",
                new XAttribute("version", "2.0"),
                new XAttribute(XNamespace.Xmlns + "newznab", newznab),
                new XElement("channel",
                    new XElement("title", "StreamHub Newznab"),
                    new XElement("description", "StreamHub Multi-Platform HLS & Mediathek Indexer"),
                    new XElement(newznab + "response",
                        new XAttribute("offset", "0"),
                        new XAttribute("total", items.Count.ToString(CultureInfo.InvariantCulture))),
                    items)));

        return rss.Declaration + Environment.NewLine + rss;
    }
}


internal sealed record NzbPayloadToken(
    string Source,
    string Provider,
    string ShowSlug,
    string ShowTitle,
    string EpisodeId,
    int Season,
    int Episode,
    string? TmdbId,
    string? TvdbId,
    string? ImdbId,
    bool IsMovie);
