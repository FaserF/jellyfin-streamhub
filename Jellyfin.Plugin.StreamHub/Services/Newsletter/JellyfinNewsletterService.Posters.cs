using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

public sealed partial class JellyfinNewsletterService
{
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
                    OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)],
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

    private async Task EnrichDigestPostersAsync(
        Models.WeeklyDigestResponse? digest,
        string? jfUrl,
        PluginConfiguration config,
        Dictionary<string, string?> tmdbCache,
        CancellationToken cancellationToken)
    {
        if (digest == null)
        {
            return;
        }

        var tmdbApiKey = config.Streaming?.TmdbApiKey;

        foreach (var rec in digest.NewInJellyfinForYou.Take(8))
        {
            var needsPoster = string.IsNullOrWhiteSpace(rec.PosterUrl) ||
                              !rec.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            if (!needsPoster && rec.ItemId is { } eid && eid != Guid.Empty)
            {
                continue;
            }

            var isMovie = string.Equals(rec.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
            BaseItem? item = null;
            if (rec.ItemId is { } id && id != Guid.Empty)
            {
                item = _libraryManager.GetItemById(id);
            }

            if (item == null && !string.IsNullOrWhiteSpace(rec.Title))
            {
                item = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { isMovie ? BaseItemKind.Movie : BaseItemKind.Series },
                    Name = rec.Title,
                    IsVirtualItem = false,
                    OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)],
                    Limit = 1
                }).FirstOrDefault();
                if (item != null)
                {
                    rec.ItemId = item.Id;
                }
            }

            if (item != null && needsPoster)
            {
                rec.PosterUrl = await ResolvePosterUrlAsync(item, isMovie, jfUrl, tmdbApiKey, tmdbCache, cancellationToken).ConfigureAwait(false);
            }
            else if (needsPoster && rec.TmdbId is > 0 && !string.IsNullOrWhiteSpace(tmdbApiKey))
            {
                rec.PosterUrl = await FetchTmdbPosterByIdAsync(isMovie, rec.TmdbId.Value, tmdbApiKey, tmdbCache, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var c in digest.NewEpisodesForYou.Take(6))
        {
            if (!string.IsNullOrWhiteSpace(c.PosterUrl) && c.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (c.SeriesId != Guid.Empty)
            {
                var item = _libraryManager.GetItemById(c.SeriesId);
                if (item != null)
                {
                    c.PosterUrl = await ResolvePosterUrlAsync(item, isMovie: false, jfUrl, tmdbApiKey, tmdbCache, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        foreach (var rec in digest.WeekendGemsAndSeerr.Take(6))
        {
            if (!string.IsNullOrWhiteSpace(rec.PosterUrl) && rec.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rec.TmdbId is > 0 && !string.IsNullOrWhiteSpace(tmdbApiKey))
            {
                var isMovie = string.Equals(rec.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
                rec.PosterUrl = await FetchTmdbPosterByIdAsync(isMovie, rec.TmdbId.Value, tmdbApiKey, tmdbCache, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<string?> FetchTmdbPosterByIdAsync(
        bool isMovie,
        int tmdbId,
        string tmdbApiKey,
        Dictionary<string, string?> tmdbCache,
        CancellationToken cancellationToken)
    {
        var key = $"id:{(isMovie ? "m" : "t")}:{tmdbId}";
        if (tmdbCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            var kind = isMovie ? "movie" : "tv";
            var url = $"https://api.themoviedb.org/3/{kind}/{tmdbId}?api_key={Uri.EscapeDataString(tmdbApiKey)}";
            var client = _httpClientFactory.CreateClient();
            using var res = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                tmdbCache[key] = null;
                return null;
            }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("poster_path", out var pp) && pp.GetString() is { Length: > 0 } posterPath)
            {
                var full = $"https://image.tmdb.org/t/p/w342{posterPath}";
                tmdbCache[key] = full;
                return full;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "TMDB digest poster lookup failed for {Type}/{Id}", isMovie ? "movie" : "tv", tmdbId);
        }

        tmdbCache[key] = null;
        return null;
    }
}
