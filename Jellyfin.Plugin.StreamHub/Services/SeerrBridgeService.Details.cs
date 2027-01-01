using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Detailed Seerr/TMDb metadata including runtime, episode count, ratings, genres, and DE flatrate streaming providers.
/// </summary>
public sealed record SeerrMediaDetails(
    int TmdbId,
    string MediaType,
    string Title,
    int? Year,
    double? Rating,
    int? VoteCount,
    int? RuntimeMinutes,
    int? NumberOfEpisodes,
    string? OriginalLanguage,
    string? PosterUrl,
    string? Overview,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> StreamingProviders,
    IReadOnlyList<string>? Credits = null);

public partial class SeerrBridgeService
{
    private static readonly TimeSpan MediaDetailsCacheTtl = TimeSpan.FromHours(6);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, SeerrMediaDetails? Details)> MediaDetailsCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void ClearMediaDetailsCacheForTests() => MediaDetailsCache.Clear();

    /// <summary>
    /// Targeted Seerr discover query (/api/v1/discover/movies or /tv) with optional genre, year, rating, and language filters.
    /// </summary>
    public async Task<IReadOnlyList<AnimeDiscoverItem>> DiscoverMediaAsync(
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken,
        int page,
        string? genreIds,
        int? minYear = null,
        double? minRating = null,
        string? originalLanguage = null,
        string sortBy = "vote_average.desc")
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return Array.Empty<AnimeDiscoverItem>();
        }

        var isMovie = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase);
        var kind = isMovie ? "movies" : "tv";
        var defaultType = isMovie ? "movie" : "tv";
        var queryParams = new List<string>
        {
            $"sortBy={Uri.EscapeDataString(sortBy)}",
            $"page={Math.Max(1, page)}"
        };

        if (!string.IsNullOrWhiteSpace(genreIds))
        {
            queryParams.Add($"genre={Uri.EscapeDataString(genreIds)}");
        }

        if (minYear.HasValue && minYear.Value > 1900)
        {
            var dateKey = isMovie ? "primaryReleaseDateGte" : "firstAirDateGte";
            queryParams.Add($"{dateKey}={minYear.Value}-01-01");
        }

        if (minRating.HasValue && minRating.Value > 0)
        {
            queryParams.Add($"voteAverageGte={minRating.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}");
        }

        if (!string.IsNullOrWhiteSpace(originalLanguage))
        {
            queryParams.Add($"language={Uri.EscapeDataString(originalLanguage.Trim().ToLowerInvariant())}");
        }

        var endpoint = $"/api/v1/discover/{kind}?{string.Join('&', queryParams)}";
        return await FetchSeerrListAsync(endpoint, config, defaultType, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetches and caches full Seerr/TMDb media details including runtime, episode count, and DE flatrate watch providers.
    /// </summary>
    public async Task<SeerrMediaDetails?> FetchMediaDetailsAsync(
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
        var cacheKey = $"{kind}:{tmdbId}";
        var now = DateTimeOffset.UtcNow;
        if (MediaDetailsCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > now)
        {
            return cached.Details;
        }

        try
        {
            using var resp = await SendSeerrRequestAsync(
                baseUrl => new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/{kind}/{tmdbId}"),
                config,
                cancellationToken).ConfigureAwait(false);
            if (resp == null || !resp.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var details = ParseMediaDetailsJson(tmdbId, kind, json);
            MediaDetailsCache[cacheKey] = (now.Add(MediaDetailsCacheTtl), details);
            TrimMediaDetailsCache(now);
            return details;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Seerr media details lookup failed for {Kind}/{TmdbId}", kind, tmdbId);
            return null;
        }
    }

    internal static SeerrMediaDetails? ParseMediaDetailsJson(int tmdbId, string kind, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var title = (TryGetStr(root, "name") ?? TryGetStr(root, "title") ?? TryGetStr(root, "originalName") ?? TryGetStr(root, "originalTitle") ?? string.Empty).Trim();
        var dateStr = TryGetStr(root, "firstAirDate") ?? TryGetStr(root, "releaseDate");
        int? year = !string.IsNullOrWhiteSpace(dateStr) && dateStr.Length >= 4 && int.TryParse(dateStr[..4], out var y) ? y : null;
        var rating = TryGetDbl(root, "voteAverage");
        var voteCount = TryGetInt(root, "voteCount");
        var numEpisodes = TryGetInt(root, "numberOfEpisodes");
        var origLang = TryGetStr(root, "originalLanguage");
        var overview = TryGetStr(root, "overview");
        var posterPath = TryGetStr(root, "posterPath");
        var posterUrl = string.IsNullOrWhiteSpace(posterPath) ? null : $"https://image.tmdb.org/t/p/w500{posterPath}";

        int? runtime = null;
        if (string.Equals(kind, "movie", StringComparison.OrdinalIgnoreCase))
        {
            runtime = TryGetInt(root, "runtime");
        }
        else
        {
            if (root.TryGetProperty("episodeRunTime", out var erEl) && erEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var val in erEl.EnumerateArray())
                {
                    if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var rt) && rt > 0)
                    {
                        runtime = rt;
                        break;
                    }
                }
            }

            if ((!runtime.HasValue || runtime.Value <= 0) &&
                root.TryGetProperty("lastEpisodeToAir", out var lastEp) &&
                lastEp.ValueKind == JsonValueKind.Object)
            {
                runtime = TryGetInt(lastEp, "runtime");
            }
        }

        var genres = new List<string>();
        if (root.TryGetProperty("genres", out var genresEl) && genresEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in genresEl.EnumerateArray())
            {
                var gName = TryGetStr(g, "name");
                if (!string.IsNullOrWhiteSpace(gName) && !genres.Contains(gName, StringComparer.OrdinalIgnoreCase))
                {
                    genres.Add(gName.Trim());
                }
            }
        }

        var providers = ExtractDeFlatrateProviders(root);
        var credits = ExtractCreditsNames(root);
        return new SeerrMediaDetails(
            tmdbId,
            kind,
            title,
            year,
            rating,
            voteCount,
            runtime is > 0 ? runtime : null,
            numEpisodes is > 0 ? numEpisodes : null,
            origLang,
            posterUrl,
            overview,
            genres,
            providers,
            credits);
    }

    private static List<string> ExtractCreditsNames(JsonElement root)
    {
        var names = new List<string>();
        void AddName(string? n)
        {
            if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                names.Add(n.Trim());
            }
        }

        if (root.TryGetProperty("createdBy", out var cbEl) && cbEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cbEl.EnumerateArray().Take(4))
            {
                AddName(TryGetStr(c, "name"));
            }
        }

        if (root.TryGetProperty("credits", out var crEl) && crEl.ValueKind == JsonValueKind.Object)
        {
            if (crEl.TryGetProperty("cast", out var castEl) && castEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in castEl.EnumerateArray().Take(6))
                {
                    AddName(TryGetStr(c, "name"));
                }
            }

            if (crEl.TryGetProperty("crew", out var crewEl) && crewEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in crewEl.EnumerateArray())
                {
                    var job = TryGetStr(c, "job");
                    if (string.Equals(job, "Director", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(job, "Series Composition", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(job, "Creator", StringComparison.OrdinalIgnoreCase))
                    {
                        AddName(TryGetStr(c, "name"));
                        if (names.Count >= 14) break;
                    }
                }
            }
        }

        return names;
    }

    /// <summary>
    /// Extracts deduplicated German flatrate streaming provider names from Seerr's watchProviders payload.
    /// Supports both array-based (<c>watchProviders: [{iso_3166_1:"DE", flatrate:[...]}]</c>) and object-based (<c>watchProviders.results.DE.flatrate</c>) shapes.
    /// </summary>
    public static List<string> ExtractDeFlatrateProviders(JsonElement root)
    {
        var providers = new List<string>();
        if (!root.TryGetProperty("watchProviders", out var wp))
        {
            return providers;
        }

        void AddFlatrate(JsonElement regionObj)
        {
            if (regionObj.ValueKind != JsonValueKind.Object ||
                !regionObj.TryGetProperty("flatrate", out var flatrate) ||
                flatrate.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var p in flatrate.EnumerateArray())
            {
                var name = TryGetStr(p, "providerName") ?? TryGetStr(p, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    var normalized = name.Trim();
                    if (!providers.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    {
                        providers.Add(normalized);
                    }
                }
            }
        }

        if (wp.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in wp.EnumerateArray())
            {
                var iso = TryGetStr(entry, "iso_3166_1") ?? TryGetStr(entry, "country");
                if (string.Equals(iso, "DE", StringComparison.OrdinalIgnoreCase))
                {
                    AddFlatrate(entry);
                }
            }
        }
        else if (wp.ValueKind == JsonValueKind.Object)
        {
            if (wp.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Object &&
                results.TryGetProperty("DE", out var deObj))
            {
                AddFlatrate(deObj);
            }
            else if (wp.TryGetProperty("DE", out var directDe))
            {
                AddFlatrate(directDe);
            }
        }

        return providers;
    }

    private static void TrimMediaDetailsCache(DateTimeOffset now)
    {
        if (MediaDetailsCache.Count <= 1024)
        {
            return;
        }

        foreach (var kv in MediaDetailsCache)
        {
            if (kv.Value.ExpiresUtc <= now)
            {
                MediaDetailsCache.TryRemove(kv.Key, out _);
            }
        }
    }

    private static string? TryGetStr(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? TryGetInt(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static double? TryGetDbl(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
}
