using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

public sealed partial class JellyfinNewsletterService
{
    private (DateTime CutoffUtc, DateTime NowUtc, List<NewsletterEntry> Movies, List<NewsletterEntry> Series, string? JellyfinUrl) CollectMedia(
        PluginConfiguration config,
        int? observedDaysOverride,
        DateTime? sinceUtcOverride,
        bool includeAnimeForPerUser)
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
        var jfUrl = ResolveJellyfinUrl(config);

        var (folderMap, locationPrefixes) = BuildCollectionFolderMap();
        var movies = CollectMoviesLocal(cutoffUtc, config, folderMap, locationPrefixes, excludedLibraries, excludedPaths, excludedGenres, jfUrl, includeAnimeForPerUser);
        var series = CollectSeriesLocal(cutoffUtc, config, folderMap, locationPrefixes, excludedLibraries, excludedPaths, excludedGenres, jfUrl, includeAnimeForPerUser);
        _logger.LogInformation("Newsletter collected {Movies} movies and {Series} series since {Cutoff:O} in {ElapsedMs}ms.",
            movies.Count, series.Count, cutoffUtc, sw.ElapsedMilliseconds);
        return (cutoffUtc, nowUtc, movies, series, jfUrl);
    }

    private List<NewsletterEntry> CollectMoviesLocal(
        DateTime cutoffUtc,
        PluginConfiguration config,
        IReadOnlyDictionary<Guid, string> folderMap,
        IReadOnlyList<(string Prefix, string Name)> locationPrefixes,
        IReadOnlyList<string> excludedLibraries,
        IReadOnlyList<string> excludedPaths,
        IReadOnlyList<string> excludedGenres,
        string? jfUrl,
        bool skipAnimeExclusion)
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
            if (added < cutoffUtc || (!string.IsNullOrWhiteSpace(movie.Path) && movie.Path.StartsWith("/config/data/data", StringComparison.OrdinalIgnoreCase))) continue;

            var folderName = ResolveFolderName(movie, folderMap, locationPrefixes);
            var sourceLabel = ResolveSourceLabel(movie, folderName);
            if (IsExcluded(movie, folderName, sourceLabel, config, excludedLibraries, excludedPaths, excludedGenres, skipAnimeExclusion)) continue;

            var isAnime = IsItemAnime(movie, folderName, sourceLabel);
            result.Add(new NewsletterEntry(
                movie.Id.ToString("N"),
                movie.Name ?? "Unknown Movie",
                sourceLabel,
                movie.ProductionYear,
                movie.CommunityRating,
                added,
                movie.Overview ?? string.Empty,
                ResolveLocalPosterUrl(movie, jfUrl),
                BuildItemUrl(jfUrl, movie.Id),
                movie.CollectionName,
                null,
                BuildExternalInfoUrl(movie, isMovie: true),
                movie.Genres,
                null,
                0,
                null,
                isAnime,
                TryParseTmdbId(movie)));
        }

        return result;
    }

    private List<NewsletterEntry> CollectSeriesLocal(
        DateTime cutoffUtc,
        PluginConfiguration config,
        IReadOnlyDictionary<Guid, string> folderMap,
        IReadOnlyList<(string Prefix, string Name)> locationPrefixes,
        IReadOnlyList<string> excludedLibraries,
        IReadOnlyList<string> excludedPaths,
        IReadOnlyList<string> excludedGenres,
        string? jfUrl,
        bool skipAnimeExclusion)
    {
        const int pageSize = 1000;
        const int maxEpisodesToScan = 4000;
        var nowUtc = DateTime.UtcNow;
        var episodesBySeries = new Dictionary<Guid, List<(DateTime AddedUtc, int? Season, int? Ep)>>();
        var epOffset = 0;
        while (epOffset < maxEpisodesToScan)
        {
            var page = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true,
                IsVirtualItem = false,
                MinDateCreated = cutoffUtc,
                OrderBy = new[] { (Jellyfin.Data.Enums.ItemSortBy.DateCreated, Jellyfin.Database.Implementations.Enums.SortOrder.Descending) },
                StartIndex = epOffset,
                Limit = pageSize,
                EnableTotalRecordCount = false,
                DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
            });
            if (page.Count == 0) break;

            foreach (var raw in page)
            {
                if (raw is not Episode e
                    || e.SeriesId == Guid.Empty
                    || (e.ParentIndexNumber ?? -1) <= 0
                    || (e.IndexNumber ?? 0) <= 0
                    || Recommendations.UserTasteProfileService.IsFutureOrPlaceholderEpisode(e, nowUtc))
                {
                    continue;
                }

                var addedEp = e.DateCreated.ToUniversalTime();
                var premiered = e.PremiereDate?.ToUniversalTime();
                if (addedEp < cutoffUtc && !(premiered.HasValue && premiered.Value >= cutoffUtc))
                {
                    continue;
                }

                if (!episodesBySeries.TryGetValue(e.SeriesId, out var list))
                {
                    list = new List<(DateTime, int?, int?)>();
                    episodesBySeries[e.SeriesId] = list;
                }

                list.Add((addedEp, e.ParentIndexNumber, e.IndexNumber));
            }

            if (page.Count < pageSize) break;
            epOffset += page.Count;
        }

        var seriesMap = new Dictionary<Guid, (Series Show, DateTime AddedUtc, int NewEpCount, string? EpRange)>();
        const int showPageSize = 500;
        var showOffset = 0;
        while (true)
        {
            var showPage = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Recursive = true,
                IsVirtualItem = false,
                MinDateCreated = cutoffUtc,
                OrderBy = new[] { (Jellyfin.Data.Enums.ItemSortBy.DateCreated, Jellyfin.Database.Implementations.Enums.SortOrder.Descending) },
                StartIndex = showOffset,
                Limit = showPageSize,
                EnableTotalRecordCount = false,
                DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
            });
            if (showPage.Count == 0) break;

            foreach (var rawShow in showPage)
            {
                if (rawShow is Series show && show.DateCreated.ToUniversalTime() >= cutoffUtc)
                {
                    seriesMap[show.Id] = (show, show.DateCreated.ToUniversalTime(), 0, null);
                }
            }

            if (showPage.Count < showPageSize) break;
            showOffset += showPage.Count;
        }

        foreach (var (seriesId, eps) in episodesBySeries)
        {
            var latestEpUtc = eps.Max(e => e.AddedUtc);
            var epRange = FormatEpisodeRange(eps.Select(e => (e.Season, e.Ep)));
            if (seriesMap.TryGetValue(seriesId, out var existing))
            {
                seriesMap[seriesId] = (existing.Show, latestEpUtc > existing.AddedUtc ? latestEpUtc : existing.AddedUtc, eps.Count, epRange);
            }
            else if (_libraryManager.GetItemById(seriesId) is Series show)
            {
                seriesMap[seriesId] = (show, latestEpUtc, eps.Count, epRange);
            }
        }

        var result = new List<NewsletterEntry>();
        foreach (var (show, added, epCount, epRange) in seriesMap.Values)
        {
            var folderName = ResolveFolderName(show, folderMap, locationPrefixes);
            var sourceLabel = ResolveSourceLabel(show, folderName);
            if (IsExcluded(show, folderName, sourceLabel, config, excludedLibraries, excludedPaths, excludedGenres, skipAnimeExclusion)) continue;

            var isAnime = IsItemAnime(show, folderName, sourceLabel);
            result.Add(new NewsletterEntry(
                show.Id.ToString("N"),
                show.Name ?? "Unknown Series",
                sourceLabel,
                show.ProductionYear,
                show.CommunityRating,
                added,
                show.Overview ?? string.Empty,
                ResolveLocalPosterUrl(show, jfUrl),
                BuildItemUrl(jfUrl, show.Id),
                null,
                null,
                BuildExternalInfoUrl(show, isMovie: false),
                show.Genres,
                null,
                epCount,
                epRange,
                isAnime,
                TryParseTmdbId(show)));
        }

        return result;
    }

    internal static int? TryParseTmdbId(BaseItem item)
        => item.ProviderIds != null
           && item.ProviderIds.TryGetValue("Tmdb", out var raw)
           && int.TryParse(raw.Trim(), out var parsed)
           && parsed > 0
            ? parsed
            : null;

    internal static string? BuildExternalInfoUrl(BaseItem item, bool isMovie)
    {
        if (item.ProviderIds != null)
        {
            if (item.ProviderIds.TryGetValue("Imdb", out var imdbId) && !string.IsNullOrWhiteSpace(imdbId))
            {
                var cleanImdb = imdbId.Trim();
                if (!cleanImdb.StartsWith("tt", StringComparison.OrdinalIgnoreCase)) cleanImdb = "tt" + cleanImdb;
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

        return !string.IsNullOrWhiteSpace(item.Name)
            ? $"https://www.themoviedb.org/search?query={Uri.EscapeDataString(item.Name.Trim())}"
            : null;
    }

    private (Dictionary<Guid, string> FolderMap, List<(string Prefix, string Name)> LocationPrefixes) BuildCollectionFolderMap()
    {
        var map = new Dictionary<Guid, string>();
        var prefixes = new List<(string Prefix, string Name)>();
        foreach (var vf in _libraryManager.GetVirtualFolders())
        {
            if (string.IsNullOrWhiteSpace(vf.Name)) continue;
            if (vf.Locations != null)
            {
                foreach (var loc in vf.Locations.Where(l => !string.IsNullOrWhiteSpace(l)))
                {
                    prefixes.Add((loc.Replace('\\', '/').TrimEnd('/') + "/", vf.Name));
                }
            }

            if (Guid.TryParse(vf.ItemId, out var vfId))
            {
                map[vfId] = vf.Name;
                if (_libraryManager.GetItemById(vfId) is CollectionFolder cf)
                {
                    foreach (var pid in cf.PhysicalFolderIds) map[pid] = vf.Name;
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
        if (folderMap.TryGetValue(item.ParentId, out var pName)) return pName;
        if (!string.IsNullOrWhiteSpace(item.Path))
        {
            var normPath = item.Path.Replace('\\', '/');
            foreach (var (prefix, name) in locationPrefixes)
            {
                if (normPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return name;
            }
        }

        var top = item.GetTopParent();
        return top != null && folderMap.TryGetValue(top.Id, out var topName) ? topName : string.Empty;
    }
}
