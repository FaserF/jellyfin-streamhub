using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

internal sealed record UserWatchStateSets(
    HashSet<string> WatchedOrStartedTitleKeys,
    HashSet<int> WatchedOrStartedTmdbIds,
    Dictionary<string, CatchUpEpisodeItem> NewRegularEpisodesByTitleKey,
    Dictionary<int, CatchUpEpisodeItem> NewRegularEpisodesByTmdbId);

public sealed partial class JellyfinNewsletterService
{
    private readonly IUserDataManager? _userDataManager;

    internal UserWatchStateSets? BuildUserWatchStateSets(
        User? user,
        DateTime cutoffUtc,
        DateTime nowUtc,
        string? jfUrl)
    {
        if (user == null || _userDataManager == null)
        {
            return null;
        }

        var watchedTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var watchedTmdbs = new HashSet<int>();
        var catchUpByTitle = new Dictionary<string, CatchUpEpisodeItem>(StringComparer.OrdinalIgnoreCase);
        var catchUpByTmdb = new Dictionary<int, CatchUpEpisodeItem>();

        var catchUpCutoff = cutoffUtc < nowUtc.AddDays(-30) ? cutoffUtc : nowUtc.AddDays(-30);

        var moviesAndSeries = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
            Recursive = true,
            DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
        });

        var seriesLookup = new Dictionary<Guid, Series>();
        var startedSeriesIds = new HashSet<Guid>();
        foreach (var item in moviesAndSeries)
        {
            if (string.IsNullOrWhiteSpace(item.Name) ||
                (!string.IsNullOrWhiteSpace(item.Path) && item.Path.StartsWith("/config/data/data", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var ud = _userDataManager.GetUserData(user, item);
            var isWatchedOrStarted = ud != null && (ud.Played || ud.PlayCount > 0 || ud.PlaybackPositionTicks > 0);
            var titleKey = RecommendationGenreHelpers.NormalizeTitleKey(item.Name);
            var tmdbId = TryParseTmdbId(item);

            if (item is Series s)
            {
                seriesLookup[s.Id] = s;
                if (isWatchedOrStarted)
                {
                    startedSeriesIds.Add(s.Id);
                    if (titleKey.Length > 0) watchedTitles.Add(titleKey);
                    if (tmdbId.HasValue) watchedTmdbs.Add(tmdbId.Value);
                }
            }
            else if (isWatchedOrStarted)
            {
                if (titleKey.Length > 0) watchedTitles.Add(titleKey);
                if (tmdbId.HasValue) watchedTmdbs.Add(tmdbId.Value);
            }
        }

        // Scan episodes strictly per started series (paginated Limit=250) so EF Core never materializes 40k+ episodes at once.
        var lastPlayedBySeries = new Dictionary<Guid, DateTime>();
        var rawUnplayedBySeries = new Dictionary<Guid, List<Episode>>();
        const int epPageSize = 250;
        var candidateSeriesIds = startedSeriesIds.Count > 0 ? startedSeriesIds : seriesLookup.Keys.ToHashSet();
        foreach (var seriesId in candidateSeriesIds)
        {
            if (!seriesLookup.ContainsKey(seriesId))
            {
                continue;
            }

            var offset = 0;
            while (true)
            {
                var page = _libraryManager.GetItemList(new InternalItemsQuery(user)
                {
                    AncestorIds = new[] { seriesId },
                    IncludeItemTypes = new[] { BaseItemKind.Episode },
                    Recursive = true,
                    OrderBy = [(ItemSortBy.SortName, Jellyfin.Database.Implementations.Enums.SortOrder.Ascending)],
                    StartIndex = offset,
                    Limit = epPageSize,
                    EnableTotalRecordCount = false,
                    DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
                });
                if (page.Count == 0)
                {
                    break;
                }

                foreach (var raw in page)
                {
                    if (raw is not Episode ep ||
                        ep.SeriesId == Guid.Empty ||
                        (ep.ParentIndexNumber ?? -1) <= 0 ||
                        (ep.IndexNumber ?? 0) <= 0 ||
                        Recommendations.UserTasteProfileService.IsFutureOrPlaceholderEpisode(ep, nowUtc))
                    {
                        continue;
                    }

                    var ud = _userDataManager.GetUserData(user, ep);
                    var playedOrPartial = ud != null && (ud.Played || ud.PlayCount > 0 || ud.PlaybackPositionTicks > 0 || ud.LastPlayedDate.HasValue);
                    if (playedOrPartial)
                    {
                        startedSeriesIds.Add(ep.SeriesId);
                        if (ud?.LastPlayedDate != null)
                        {
                            var lp = ud.LastPlayedDate.Value.ToUniversalTime();
                            if (!lastPlayedBySeries.TryGetValue(ep.SeriesId, out var prev) || lp > prev)
                            {
                                lastPlayedBySeries[ep.SeriesId] = lp;
                            }
                        }

                        if (seriesLookup.TryGetValue(ep.SeriesId, out var ser))
                        {
                            var tk = RecommendationGenreHelpers.NormalizeTitleKey(ser.Name);
                            var tid = TryParseTmdbId(ser);
                            if (tk.Length > 0) watchedTitles.Add(tk);
                            if (tid.HasValue) watchedTmdbs.Add(tid.Value);
                        }

                        continue;
                    }

                    if (!rawUnplayedBySeries.TryGetValue(ep.SeriesId, out var list))
                    {
                        list = new List<Episode>();
                        rawUnplayedBySeries[ep.SeriesId] = list;
                    }

                    list.Add(ep);
                }

                if (page.Count < epPageSize)
                {
                    break;
                }

                offset += page.Count;
            }
        }

        // Anti-.strm re-sync filter: episode is recent only if PremiereDate is in window OR DateCreated arrived AFTER series' lastPlayedDate.
        var newUnplayedBySeries = new Dictionary<Guid, List<Episode>>();
        foreach (var (seriesId, list) in rawUnplayedBySeries)
        {
            lastPlayedBySeries.TryGetValue(seriesId, out var lastPlayed);
            var recent = list.Where(ep =>
            {
                var premiereUtc = ep.PremiereDate?.ToUniversalTime();
                if (premiereUtc.HasValue && premiereUtc.Value <= nowUtc && premiereUtc.Value >= catchUpCutoff)
                {
                    return true;
                }

                var addedUtc = ep.DateCreated.ToUniversalTime();
                return addedUtc >= catchUpCutoff && lastPlayed != default && addedUtc > lastPlayed;
            }).ToList();

            if (recent.Count > 0)
            {
                newUnplayedBySeries[seriesId] = recent;
            }
        }

        foreach (var (seriesId, eps) in newUnplayedBySeries)
        {
            if (!startedSeriesIds.Contains(seriesId) || !seriesLookup.TryGetValue(seriesId, out var show))
            {
                continue;
            }

            var nextEp = eps.OrderBy(e => e.ParentIndexNumber).ThenBy(e => e.IndexNumber).First();
            var nextLabel = $"S{nextEp.ParentIndexNumber!.Value:D2}E{nextEp.IndexNumber!.Value:D2}";
            var tmdbId = TryParseTmdbId(show);
            var titleKey = RecommendationGenreHelpers.NormalizeTitleKey(show.Name);
            var item = new CatchUpEpisodeItem
            {
                SeriesId = show.Id,
                SeriesTitle = show.Name ?? "Unknown Series",
                NextEpisodeId = nextEp.Id,
                NextEpisodeLabel = nextLabel,
                NextEpisodeTitle = nextEp.Name ?? string.Empty,
                RuntimeMinutes = nextEp.RunTimeTicks is > 0 ? (int)Math.Max(1, Math.Round(TimeSpan.FromTicks(nextEp.RunTimeTicks.Value).TotalMinutes)) : null,
                NewEpisodeCount = eps.Count,
                WindowDays = Math.Max(1, (int)Math.Round((nowUtc - catchUpCutoff).TotalDays)),
                Year = show.ProductionYear,
                Genres = (show.Genres ?? Array.Empty<string>()).ToList(),
                Rating = show.CommunityRating,
                PosterUrl = ResolveLocalPosterUrl(show, jfUrl),
                TmdbId = tmdbId,
                IsAnime = IsItemAnime(show, string.Empty, "Local"),
                Reason = eps.Count > 1 ? $"+{eps.Count} new episodes ({nextLabel})" : $"New episode {nextLabel}",
                MediaUrl = BuildItemUrl(jfUrl, nextEp.Id),
                LatestEpisodeUtc = eps.Max(e => e.DateCreated.ToUniversalTime())
            };

            if (titleKey.Length > 0 && !catchUpByTitle.ContainsKey(titleKey)) catchUpByTitle[titleKey] = item;
            if (tmdbId.HasValue && !catchUpByTmdb.ContainsKey(tmdbId.Value)) catchUpByTmdb[tmdbId.Value] = item;
        }

        return new UserWatchStateSets(watchedTitles, watchedTmdbs, catchUpByTitle, catchUpByTmdb);
    }

    internal static (List<NewsletterEntry> Movies, List<NewsletterEntry> Series, List<CatchUpEpisodeItem> CatchUp) FilterByWatchState(
        IReadOnlyList<NewsletterEntry> movies,
        IReadOnlyList<NewsletterEntry> series,
        UserWatchStateSets? watchState,
        bool includeWatchedOrInProgress,
        bool isDe)
    {
        if (watchState == null)
        {
            return (movies.ToList(), series.ToList(), new List<CatchUpEpisodeItem>());
        }

        var catchUpMap = new Dictionary<string, CatchUpEpisodeItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in watchState.NewRegularEpisodesByTitleKey.Values.Concat(watchState.NewRegularEpisodesByTmdbId.Values))
        {
            var key = RecommendationGenreHelpers.NormalizeTitleKey(item.SeriesTitle);
            if (!catchUpMap.ContainsKey(key))
            {
                var localizedReason = item.NewEpisodeCount > 1
                    ? (isDe ? $"{item.NextEpisodeLabel} (+{item.NewEpisodeCount} neue Folgen)" : $"{item.NextEpisodeLabel} (+{item.NewEpisodeCount} new episodes)")
                    : (isDe ? $"Neue Folge {item.NextEpisodeLabel}" : $"New episode {item.NextEpisodeLabel}");
                catchUpMap[key] = new CatchUpEpisodeItem
                {
                    SeriesId = item.SeriesId,
                    SeriesTitle = item.SeriesTitle,
                    NextEpisodeId = item.NextEpisodeId,
                    NextEpisodeLabel = item.NextEpisodeLabel,
                    NextEpisodeTitle = item.NextEpisodeTitle,
                    RuntimeMinutes = item.RuntimeMinutes,
                    NewEpisodeCount = item.NewEpisodeCount,
                    WindowDays = item.WindowDays,
                    LibraryName = item.LibraryName,
                    Year = item.Year,
                    Genres = item.Genres,
                    Rating = item.Rating,
                    PosterUrl = item.PosterUrl,
                    TmdbId = item.TmdbId,
                    IsAnime = item.IsAnime,
                    Reason = localizedReason,
                    MediaUrl = item.MediaUrl,
                    LatestEpisodeUtc = item.LatestEpisodeUtc
                };
            }
        }

        if (includeWatchedOrInProgress)
        {
            return (movies.ToList(), series.ToList(), catchUpMap.Values.OrderByDescending(c => c.LatestEpisodeUtc ?? DateTimeOffset.MinValue).ToList());
        }

        var filteredMovies = movies.Where(m => !IsWatchedOrStarted(m.Title, m.TmdbId, watchState)).ToList();
        var filteredSeries = new List<NewsletterEntry>(series.Count);
        foreach (var s in series)
        {
            var key = RecommendationGenreHelpers.NormalizeTitleKey(s.Title);
            var matchedWatched = IsWatchedOrStarted(s.Title, s.TmdbId, watchState);
            if (!matchedWatched)
            {
                filteredSeries.Add(s);
                continue;
            }

            // Already-started/completed series with new unplayed regular episodes go ONLY into "Neue Folgen deiner Serien & Animes".
            if ((s.TmdbId.HasValue && watchState.NewRegularEpisodesByTmdbId.ContainsKey(s.TmdbId.Value)) ||
                (key.Length > 0 && watchState.NewRegularEpisodesByTitleKey.ContainsKey(key)))
            {
                continue;
            }
        }

        return (filteredMovies, filteredSeries, catchUpMap.Values.OrderByDescending(c => c.LatestEpisodeUtc ?? DateTimeOffset.MinValue).ToList());
    }

    internal static bool IsWatchedOrStarted(string? title, int? tmdbId, UserWatchStateSets watchState)
    {
        if (tmdbId.HasValue && watchState.WatchedOrStartedTmdbIds.Contains(tmdbId.Value))
        {
            return true;
        }

        var key = RecommendationGenreHelpers.NormalizeTitleKey(title);
        return key.Length > 0 && watchState.WatchedOrStartedTitleKeys.Contains(key);
    }
}
