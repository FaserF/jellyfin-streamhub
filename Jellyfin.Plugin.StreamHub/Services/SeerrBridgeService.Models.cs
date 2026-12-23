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

public partial class SeerrBridgeService
{
    private async Task<List<AnimeDiscoverItem>> QueryJikanAsync(string? query, CancellationToken cancellationToken)
    {
        var results = new List<AnimeDiscoverItem>();
        try
        {
            var url = string.IsNullOrWhiteSpace(query)
                ? "https://api.jikan.moe/v4/top/anime?filter=airing&limit=20"
                : $"https://api.jikan.moe/v4/anime?q={Uri.EscapeDataString(query)}&limit=20";

            using var resp = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return results;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<JikanSearchResponse>(json);
            if (parsed?.Data == null)
            {
                return results;
            }

            foreach (var d in parsed.Data)
            {
                var title = d.TitleEnglish ?? d.Title ?? "Unknown";
                results.Add(new AnimeDiscoverItem(
                    d.MalId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    title,
                    d.Synopsis,
                    d.Images?.Jpg?.ImageUrl,
                    d.Score,
                    d.Year,
                    "jikan",
                    ToSlug(title)));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Jikan discovery query failed");
        }

        return results;
    }

    internal static string ToSlug(string title)
    {
        var sb = new StringBuilder(title.Length);
        var lastDash = false;
        foreach (var ch in title.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }

        return sb.ToString().TrimEnd('-');
    }

    private sealed class SeerrSearchResponse
    {
        [JsonPropertyName("results")] public List<SeerrResult>? Results { get; set; }
    }

    private sealed class SeerrResult
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("mediaType")] public string? MediaType { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("originalName")] public string? OriginalName { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("originalTitle")] public string? OriginalTitle { get; set; }
        [JsonPropertyName("overview")] public string? Overview { get; set; }
        [JsonPropertyName("posterPath")] public string? PosterPath { get; set; }
        [JsonPropertyName("voteAverage")] public double? VoteAverage { get; set; }
        [JsonPropertyName("voteCount")] public int? VoteCount { get; set; }
        [JsonPropertyName("originalLanguage")] public string? OriginalLanguage { get; set; }
        [JsonPropertyName("genreIds")] public List<int>? GenreIds { get; set; }
        [JsonPropertyName("mediaInfo")] public SeerrMediaInfo? MediaInfo { get; set; }
        [JsonPropertyName("firstAirDate")] public string? FirstAirDate { get; set; }
        [JsonPropertyName("releaseDate")] public string? ReleaseDate { get; set; }
    }

    private sealed class SeerrMediaInfo
    {
        [JsonPropertyName("status")] public int Status { get; set; }
    }

    private sealed class JikanSearchResponse
    {
        [JsonPropertyName("data")] public List<JikanAnime>? Data { get; set; }
    }

    private sealed class JikanAnime
    {
        [JsonPropertyName("mal_id")] public int MalId { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("title_english")] public string? TitleEnglish { get; set; }
        [JsonPropertyName("synopsis")] public string? Synopsis { get; set; }
        [JsonPropertyName("score")] public double? Score { get; set; }
        [JsonPropertyName("year")] public int? Year { get; set; }
        [JsonPropertyName("images")] public JikanImages? Images { get; set; }
    }

    private sealed class JikanImages
    {
        [JsonPropertyName("jpg")] public JikanJpg? Jpg { get; set; }
    }

    private sealed class JikanJpg
    {
        [JsonPropertyName("image_url")] public string? ImageUrl { get; set; }
    }

    private async Task<(int ServerId, int ProfileId, string? RootFolder)?> TryResolveAnimeMovieRoutingAsync(
        string baseUrl,
        string apiKey,
        int tmdbId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var movieReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/movie/{tmdbId}");
            movieReq.Headers.Add("X-Api-Key", apiKey);
            using var movieResp = await _httpClient.SendAsync(movieReq, cancellationToken).ConfigureAwait(false);
            if (!movieResp.IsSuccessStatusCode)
            {
                return null;
            }

            using var movieDoc = JsonDocument.Parse(await movieResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var root = movieDoc.RootElement;
            var isAnimation = root.TryGetProperty("genres", out var genres) &&
                              genres.ValueKind == JsonValueKind.Array &&
                              genres.EnumerateArray().Any(g => g.TryGetProperty("id", out var gid) && gid.TryGetInt32(out var idVal) && idVal == 16);
            var origLang = root.TryGetProperty("originalLanguage", out var langEl) ? langEl.GetString() : null;
            var hasAnimeKeyword = root.TryGetProperty("keywords", out var kwEl) &&
                                  kwEl.ValueKind == JsonValueKind.Array &&
                                  kwEl.EnumerateArray().Any(k => k.TryGetProperty("name", out var kn) &&
                                      string.Equals(kn.GetString(), "anime", StringComparison.OrdinalIgnoreCase));

            if (!isAnimation || (!string.Equals(origLang, "ja", StringComparison.OrdinalIgnoreCase) && !hasAnimeKeyword))
            {
                return null;
            }

            using var radarrReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/settings/radarr");
            radarrReq.Headers.Add("X-Api-Key", apiKey);
            using var radarrResp = await _httpClient.SendAsync(radarrReq, cancellationToken).ConfigureAwait(false);
            if (!radarrResp.IsSuccessStatusCode)
            {
                return null;
            }

            using var radarrDoc = JsonDocument.Parse(await radarrResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (radarrDoc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            JsonElement? selected = null;
            foreach (var srv in radarrDoc.RootElement.EnumerateArray())
            {
                var isDefault = srv.TryGetProperty("isDefault", out var dEl) && dEl.ValueKind == JsonValueKind.True;
                var is4k = srv.TryGetProperty("is4k", out var fEl) && fEl.ValueKind == JsonValueKind.True;
                if (isDefault && !is4k)
                {
                    selected = srv;
                    break;
                }

                selected ??= is4k ? null : srv;
            }

            if (selected is not { } radarr)
            {
                return null;
            }

            var serverId = radarr.TryGetProperty("id", out var sidEl) && sidEl.TryGetInt32(out var sid) ? sid : 0;
            var animeProfileId = radarr.TryGetProperty("activeAnimeProfileId", out var apEl) && apEl.TryGetInt32(out var apId) ? apId : 0;
            var animeDir = radarr.TryGetProperty("activeAnimeDirectory", out var adEl) ? adEl.GetString() : null;
            if (animeProfileId <= 0)
            {
                return null;
            }

            return (serverId, animeProfileId, animeDir);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not resolve Seerr Radarr anime profile for TMDB {TmdbId}", tmdbId);
            return null;
        }
    }

    private static readonly object AvailabilityScanLock = new();
    private static DateTime _lastAvailabilityScanUtc = DateTime.MinValue;
    private static DateTimeOffset _lastLibraryRecentSyncUtc = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastLibraryAvailabilitySyncUtc = DateTimeOffset.MinValue;

    /// <summary>
    /// Returns candidate Seerr base URLs (configured URL plus local fallback when targeting the jellyseerr Docker alias).
    /// </summary>
    public static IReadOnlyList<string> ResolveSeerrCandidateBaseUrls(string? seerrUrl)
    {
        if (string.IsNullOrWhiteSpace(seerrUrl))
        {
            return Array.Empty<string>();
        }

        var trimmed = seerrUrl.Trim().TrimEnd('/');
        var list = new List<string> { trimmed };
        if (trimmed.Contains("//jellyseerr:", StringComparison.OrdinalIgnoreCase) &&
            !list.Any(u => string.Equals(u, "http://127.0.0.1:5055", StringComparison.OrdinalIgnoreCase)))
        {
            list.Add("http://127.0.0.1:5055");
        }

        return list;
    }

    internal async Task<HttpResponseMessage?> SendSeerrRequestAsync(
        Func<string, HttpRequestMessage> requestFactory,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var candidates = ResolveSeerrCandidateBaseUrls(config.SeerrUrl);
        if (candidates.Count == 0 || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return null;
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            var baseUrl = candidates[i];
            try
            {
                using var req = requestFactory(baseUrl);
                if (!req.Headers.Contains("X-Api-Key"))
                {
                    req.Headers.TryAddWithoutValidation("X-Api-Key", config.SeerrApiKey.Trim());
                }

                var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
                if ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403 || (int)resp.StatusCode >= 500)
                {
                    _logger.LogWarning("Seerr request {Method} {Url} returned HTTP {Status}", req.Method, req.RequestUri, (int)resp.StatusCode);
                }

                return resp;
            }
            catch (HttpRequestException ex) when (i < candidates.Count - 1)
            {
                _logger.LogDebug(ex, "Seerr request failed on {BaseUrl}; retrying fallback host", baseUrl);
            }
        }

        return null;
    }

    internal async Task<(string Title, string? Year)?> ResolveMediaTitleAsync(
        int tmdbId,
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        if (tmdbId <= 0 || string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return null;
        }

        var kind = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
        try
        {
            using var resp = await SendSeerrRequestAsync(
                baseUrl => new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/{kind}/{tmdbId}"),
                config,
                cancellationToken).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var title = (root.TryGetProperty("name", out var nEl) ? nEl.GetString() : null)
                ?? (root.TryGetProperty("title", out var tEl) ? tEl.GetString() : null);
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var dateStr = (root.TryGetProperty("firstAirDate", out var faEl) ? faEl.GetString() : null)
                ?? (root.TryGetProperty("releaseDate", out var rdEl) ? rdEl.GetString() : null);
            var year = !string.IsNullOrWhiteSpace(dateStr) && dateStr.Length >= 4 ? dateStr[..4] : null;
            return (title.Trim(), year);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Seerr media title lookup failed for {Kind}/{TmdbId}", kind, tmdbId);
            return null;
        }
    }

    internal async Task TriggerSeerrAvailabilityScanAsync(PluginConfiguration config, CancellationToken cancellationToken = default, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return;
        }

        lock (AvailabilityScanLock)
        {
            if (!force && (DateTime.UtcNow - _lastAvailabilityScanUtc) < TimeSpan.FromMinutes(2))
            {
                return;
            }

            _lastAvailabilityScanUtc = DateTime.UtcNow;
        }

        foreach (var job in new[] { "jellyfin-recently-added-scan", "availability-sync" })
        {
            try
            {
                using var resp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/{job}/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                if (resp is not null)
                {
                    _logger.LogInformation("Triggered Seerr {Job}: HTTP {Status}", job, (int)resp.StatusCode);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not trigger Seerr job {Job}", job);
            }
        }
    }

    /// <summary>
    /// Triggers throttled Seerr library/availability sync jobs after StreamHub adds or prunes media.
    /// </summary>
    public async Task TriggerLibrarySyncAsync(
        PluginConfiguration config,
        bool includeFullAndAvailability,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        try
        {
            if ((now - _lastLibraryRecentSyncUtc) >= TimeSpan.FromMinutes(3))
            {
                _lastLibraryRecentSyncUtc = now;
                using var recentResp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/jellyfin-recently-added-scan/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                if (recentResp is not null)
                {
                    _logger.LogDebug("Triggered Seerr jellyfin-recently-added-scan (HTTP {Status})", (int)recentResp.StatusCode);
                }
            }

            if (includeFullAndAvailability && (now - _lastLibraryAvailabilitySyncUtc) >= TimeSpan.FromMinutes(15))
            {
                _lastLibraryAvailabilitySyncUtc = now;
                using var fullResp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/jellyfin-full-scan/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                using var availResp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/availability-sync/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                _logger.LogInformation(
                    "Triggered Seerr full-scan ({FullStatus}) and availability-sync ({AvailStatus}) after StreamHub changes.",
                    fullResp is null ? 0 : (int)fullResp.StatusCode,
                    availResp is null ? 0 : (int)availResp.StatusCode);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not trigger Seerr library sync after StreamHub run");
        }
    }
}
