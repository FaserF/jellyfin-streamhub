using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Media discovery item returned by Seerr or Jikan fallback.
/// </summary>
public sealed record AnimeDiscoverItem(
    string Id,
    string Title,
    string? Overview,
    string? PosterUrl,
    double? Rating,
    int? Year,
    string Source,
    string? Slug,
    string MediaType = "tv",
    int? VoteCount = null,
    string? OriginalLanguage = null,
    IReadOnlyList<int>? GenreIds = null,
    bool AlreadyInSeerr = false);

/// <summary>
/// Bridge to Seerr (Jellyseerr) API for anime-filtered discovery, request tracking, and notifications,
/// with automatic Jikan v4 fallback when Seerr is not configured.
/// </summary>
public partial class SeerrBridgeService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<SeerrBridgeService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SeerrBridgeService"/> class.
    /// </summary>
    public SeerrBridgeService(HttpClient httpClient, ILogger<SeerrBridgeService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Discovers or searches anime via Seerr (genre=16 Animation) or Jikan v4 fallback.
    /// </summary>
    public async Task<IReadOnlyList<AnimeDiscoverItem>> DiscoverAnimeAsync(
        string? query,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(config.SeerrUrl) && !string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            var seerrItems = await QuerySeerrAsync(query, config, cancellationToken).ConfigureAwait(false);
            if (seerrItems.Count > 0)
            {
                return seerrItems;
            }
        }

        return await QueryJikanAsync(query, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Searches Seerr (/api/v1/search) for any movie or TV series without forcing an anime genre filter.
    /// </summary>
    public async Task<IReadOnlyList<AnimeDiscoverItem>> SearchMediaAsync(
        string query,
        string? mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) ||
            string.IsNullOrWhiteSpace(config.SeerrUrl) ||
            string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return Array.Empty<AnimeDiscoverItem>();
        }

        var endpoint = $"{config.SeerrUrl.TrimEnd('/')}/api/v1/search?query={Uri.EscapeDataString(query)}";
        var items = await FetchSeerrListAsync(endpoint, config, null, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return items;
        }

        var expected = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
        return items.FindAll(i => string.Equals(i.MediaType, expected, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Discovers movies or TV series via Seerr (/api/v1/discover/movies or /discover/tv) with full metadata.
    /// </summary>
    public async Task<IReadOnlyList<AnimeDiscoverItem>> DiscoverMediaAsync(
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken = default,
        int page = 1,
        string sortBy = "popularity.desc")
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return Array.Empty<AnimeDiscoverItem>();
        }

        var kind = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movies" : "tv";
        var defaultType = kind == "movies" ? "movie" : "tv";
        var endpoint = $"{config.SeerrUrl.TrimEnd('/')}/api/v1/discover/{kind}?sortBy={Uri.EscapeDataString(sortBy)}&page={Math.Max(1, page)}";

        return await FetchSeerrListAsync(endpoint, config, defaultType, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetches TMDb/Seerr recommended titles for a watched seed item (/api/v1/movie/{id}/recommendations or /tv/{id}/recommendations).
    /// </summary>
    public async Task<IReadOnlyList<AnimeDiscoverItem>> GetRecommendationsAsync(
        int tmdbId,
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (tmdbId <= 0 || string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return Array.Empty<AnimeDiscoverItem>();
        }

        var kind = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
        var endpoint = $"{config.SeerrUrl.TrimEnd('/')}/api/v1/{kind}/{tmdbId}/recommendations";
        return await FetchSeerrListAsync(endpoint, config, kind, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetches TMDb/Seerr similar titles for a watched seed item (/api/v1/movie/{id}/similar or /tv/{id}/similar).
    /// </summary>
    public async Task<IReadOnlyList<AnimeDiscoverItem>> GetSimilarAsync(
        int tmdbId,
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (tmdbId <= 0 || string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return Array.Empty<AnimeDiscoverItem>();
        }

        var kind = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
        var endpoint = $"{config.SeerrUrl.TrimEnd('/')}/api/v1/{kind}/{tmdbId}/similar";
        return await FetchSeerrListAsync(endpoint, config, kind, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Submits a movie or TV request to Seerr (/api/v1/request).
    /// </summary>
    public async Task<bool> RequestMediaAsync(
        string title,
        int tmdbId,
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey) || tmdbId <= 0)
        {
            return false;
        }

        var isMovie = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase);
        (int ServerId, int ProfileId, string? RootFolder)? animeRouting = null;
        int[] tvSeasons = new[] { 1 };
        try
        {
            var primaryBase = ResolveSeerrCandidateBaseUrls(config.SeerrUrl)[0];
            if (isMovie)
            {
                animeRouting = await TryResolveAnimeMovieRoutingAsync(primaryBase, config.SeerrApiKey, tmdbId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                tvSeasons = await ResolveAiredSeasonNumbersAsync(primaryBase, config.SeerrApiKey, tmdbId, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Seerr preflight routing lookup failed for {Title}", title);
        }

        try
        {
            using var resp = await SendSeerrRequestAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/request");
                object payloadObj;
                if (isMovie)
                {
                    payloadObj = animeRouting is { } r
                        ? new { mediaType = "movie", mediaId = tmdbId, serverId = r.ServerId, profileId = r.ProfileId, rootFolder = r.RootFolder }
                        : new { mediaType = "movie", mediaId = tmdbId };
                }
                else
                {
                    payloadObj = new { mediaType = "tv", mediaId = tmdbId, seasons = tvSeasons };
                }

                req.Content = new StringContent(JsonSerializer.Serialize(payloadObj), Encoding.UTF8, "application/json");
                return req;
            }, config, cancellationToken).ConfigureAwait(false);

            if (resp is null)
            {
                return false;
            }

            _logger.LogInformation("Seerr {MediaType} request for {Title} (TMDB {TmdbId}): {Status}", isMovie ? "movie" : "tv", LogSanitizer.Sanitize(title), tmdbId, resp.StatusCode);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Seerr request failed for {Title}", LogSanitizer.Sanitize(title));
            return false;
        }
    }

    /// <summary>
    /// Registers or notifies a fulfilled anime request in Seerr if configured.
    /// </summary>
    public async Task<bool> NotifyFulfilledAsync(
        string title,
        int? tmdbId,
        string username,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (!config.EnableNotifications ||
            string.IsNullOrWhiteSpace(config.SeerrUrl) ||
            string.IsNullOrWhiteSpace(config.SeerrApiKey) ||
            !tmdbId.HasValue)
        {
            return false;
        }

        if (string.Equals(username, "Seerr-Rescue", StringComparison.OrdinalIgnoreCase))
        {
            await TriggerSeerrAvailabilityScanAsync(config, cancellationToken, force: false).ConfigureAwait(false);
            return true;
        }

        try
        {
            var primaryBase = ResolveSeerrCandidateBaseUrls(config.SeerrUrl)[0];
            var seasons = await ResolveAiredSeasonNumbersAsync(primaryBase, config.SeerrApiKey, tmdbId.Value, cancellationToken).ConfigureAwait(false);
            using var resp = await SendSeerrRequestAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/request");
                var payload = JsonSerializer.Serialize(new
                {
                    mediaType = "tv",
                    mediaId = tmdbId.Value,
                    seasons
                });
                req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                return req;
            }, config, cancellationToken).ConfigureAwait(false);

            if (resp is null)
            {
                return false;
            }

            _logger.LogInformation("Seerr request notification for {Title} ({User}): {Status}", LogSanitizer.Sanitize(title), LogSanitizer.Sanitize(username), resp.StatusCode);
            if (resp.IsSuccessStatusCode)
            {
                await TriggerSeerrAvailabilityScanAsync(config, cancellationToken, force: false).ConfigureAwait(false);
            }

            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Seerr notification failed for {Title}", LogSanitizer.Sanitize(title));
            return false;
        }
    }


    internal async Task<int[]> ResolveAiredSeasonNumbersAsync(string seerrBaseUrl, string apiKey, int tmdbId, CancellationToken cancellationToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{seerrBaseUrl.TrimEnd('/')}/api/v1/tv/{tmdbId}");
            req.Headers.Add("X-Api-Key", apiKey);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new[] { 1 };
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("seasons", out var seasonsEl) && seasonsEl.ValueKind == JsonValueKind.Array)
            {
                var list = new List<int>();
                foreach (var s in seasonsEl.EnumerateArray())
                {
                    var sNum = s.TryGetProperty("seasonNumber", out var snEl) && snEl.TryGetInt32(out var sn) ? sn : 0;
                    var epCount = s.TryGetProperty("episodeCount", out var ecEl) && ecEl.TryGetInt32(out var ec) ? ec : 0;
                    if (sNum > 0 && epCount > 0) list.Add(sNum);
                }
                if (list.Count > 0) return list.Distinct().OrderBy(n => n).ToArray();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not resolve aired seasons for TMDB {TmdbId}; defaulting to season 1", tmdbId);
        }
        return new[] { 1 };
    }



    private async Task<List<AnimeDiscoverItem>> QuerySeerrAsync(
        string? query,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var baseUrl = config.SeerrUrl.TrimEnd('/');
        var endpoint = string.IsNullOrWhiteSpace(query)
            ? $"{baseUrl}/api/v1/discover/tv?genre=16&sortBy=popularity.desc"
            : $"{baseUrl}/api/v1/search?query={Uri.EscapeDataString(query)}";
        return await FetchSeerrListAsync(endpoint, config, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<AnimeDiscoverItem>> FetchSeerrListAsync(
        string endpoint,
        PluginConfiguration config,
        string? defaultMediaType,
        CancellationToken cancellationToken)
    {
        var results = new List<AnimeDiscoverItem>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
            req.Headers.Add("X-Api-Key", config.SeerrApiKey);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return results;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<SeerrSearchResponse>(json);
            if (parsed?.Results == null)
            {
                return results;
            }

            foreach (var r in parsed.Results)
            {
                var itemType = r.MediaType ?? defaultMediaType ?? "tv";
                if (!string.Equals(itemType, "tv", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(itemType, "movie", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var title = r.Name ?? r.OriginalName ?? r.Title ?? r.OriginalTitle ?? "Unknown";
                var poster = string.IsNullOrWhiteSpace(r.PosterPath)
                    ? null
                    : $"https://image.tmdb.org/t/p/w500{r.PosterPath}";
                int? year = null;
                var dateStr = r.FirstAirDate ?? r.ReleaseDate;
                if (!string.IsNullOrWhiteSpace(dateStr) && dateStr.Length >= 4 && int.TryParse(dateStr[..4], out var y))
                {
                    year = y;
                }

                var alreadyInSeerr = r.MediaInfo != null && r.MediaInfo.Status >= 2;
                results.Add(new AnimeDiscoverItem(
                    r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    title,
                    r.Overview,
                    poster,
                    r.VoteAverage,
                    year,
                    "seerr",
                    ToSlug(title),
                    itemType.ToLowerInvariant(),
                    r.VoteCount,
                    r.OriginalLanguage,
                    r.GenreIds,
                    alreadyInSeerr));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Seerr discovery query failed for {Endpoint}", LogSanitizer.Sanitize(endpoint));
        }

        return results;
    }

}
