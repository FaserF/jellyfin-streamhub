using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class UserTasteProfileService
{
    private const int EpisodePageSize = 250;
    private static readonly TimeSpan RollupCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTime ExpiresUtc, Dictionary<Guid, EpisodeRollup> Data)> RollupCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTime ExpiresUtc, List<CatchUpEpisodeItem> Data)> CatchUpCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, System.Threading.SemaphoreSlim> RollupLocks = new();

    private Dictionary<Guid, EpisodeRollup> BuildEpisodeRollups(
        Jellyfin.Database.Implementations.Entities.User user,
        IReadOnlyList<RecommendationLibraryInfo> libraries)
    {
        var userLock = RollupLocks.GetOrAdd(user.Id, _ => new System.Threading.SemaphoreSlim(1, 1));
        userLock.Wait();
        try
        {
            if (RollupCache.TryGetValue(user.Id, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                return cached.Data;
            }

            var acc = new Dictionary<Guid, (int Played, int Total, int MaxPlay, int RewatchEps, DateTime? LastPlayed, bool HasPartial, List<EpisodeMeta> Regulars)>();
            var seenEpisodeIds = new HashSet<Guid>();
            var nowUtc = DateTime.UtcNow;

            foreach (var lib in libraries)
            {
                // Exclude non-TV/excluded libraries early so we never scan irrelevant items.
                if (lib.Name.Contains("YouTube", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Bücher", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Books", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Playlist", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Sammlungen", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Collection", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Filme", StringComparison.OrdinalIgnoreCase) ||
                    lib.Name.Contains("Movies", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Paginate series first, then query episodes strictly per-series so EF Core never materializes 40k+ episodes at once.
                var seriesQuery = new InternalItemsQuery(user)
                {
                    ParentId = lib.Id,
                    IncludeItemTypes = new[] { BaseItemKind.Series },
                    Recursive = true,
                    DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
                };

                var seriesList = _libraryManager.GetItemList(seriesQuery);
                foreach (var series in seriesList)
                {
                    var offset = 0;
                    while (true)
                    {
                        var epQuery = new InternalItemsQuery(user)
                        {
                            AncestorIds = new[] { series.Id },
                            IncludeItemTypes = new[] { BaseItemKind.Episode },
                            Recursive = true,
                            StartIndex = offset,
                            Limit = EpisodePageSize,
                            EnableTotalRecordCount = false,
                            DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
                        };

                        var page = _libraryManager.GetItemList(epQuery);
                        if (page.Count == 0)
                        {
                            break;
                        }

                        foreach (var raw in page)
                        {
                            if (raw is not Episode ep || !seenEpisodeIds.Add(ep.Id) || ep.SeriesId == Guid.Empty)
                            {
                                continue;
                            }

                            // Exclude Season 0 specials AND future / TBA placeholder episodes.
                            var seasonNum = ep.ParentIndexNumber ?? -1;
                            if (seasonNum == 0 || IsFutureOrPlaceholderEpisode(ep, nowUtc))
                            {
                                continue;
                            }

                            acc.TryGetValue(ep.SeriesId, out var cur);
                            var regulars = cur.Regulars ?? new List<EpisodeMeta>();
                            var ud = _userDataManager.GetUserData(user, ep);
                            var playCount = ud?.PlayCount ?? 0;
                            // .strm RunTimeTicks=0 frontier fix: treat LastPlayedDate / PlaybackPositionTicks as engaged when resolving NextEpisode.
                            var isPlayed = ud != null && (ud.Played || playCount > 0 || ud.LastPlayedDate.HasValue);
                            var playedInc = isPlayed ? 1 : 0;
                            var maxPlay = Math.Max(Math.Max(1, cur.MaxPlay), playCount);
                            var rewatchInc = playCount >= 2 ? 1 : 0;
                            var partial = cur.HasPartial || (ud != null && ud.PlaybackPositionTicks > 0 && !isPlayed);
                            var last = cur.LastPlayed;
                            if (ud?.LastPlayedDate != null && (last == null || ud.LastPlayedDate > last))
                            {
                                last = ud.LastPlayedDate;
                            }

                            var epNum = ep.IndexNumber ?? 0;
                            if (seasonNum > 0 && epNum > 0)
                            {
                                int? runtimeMin = ep.RunTimeTicks.HasValue && ep.RunTimeTicks.Value > 0
                                    ? (int)Math.Max(1, Math.Round(TimeSpan.FromTicks(ep.RunTimeTicks.Value).TotalMinutes))
                                    : null;
                                regulars.Add(new EpisodeMeta(
                                    ep.Id,
                                    seasonNum,
                                    epNum,
                                    ep.Name ?? string.Empty,
                                    runtimeMin,
                                    ToUtcOffset(ep.DateCreated),
                                    ToUtcOffset(ep.PremiereDate),
                                    isPlayed));
                            }

                            acc[ep.SeriesId] = (cur.Played + playedInc, cur.Total + 1, maxPlay, cur.RewatchEps + rewatchInc, last, partial, regulars);
                        }

                        if (page.Count < EpisodePageSize)
                        {
                            break;
                        }

                        offset += page.Count;
                    }
                }
            }

            var result = acc.ToDictionary(
                kv => kv.Key,
                kv => new EpisodeRollup(kv.Value.Played, kv.Value.Total, Math.Max(1, kv.Value.MaxPlay), kv.Value.RewatchEps, kv.Value.LastPlayed, kv.Value.HasPartial, kv.Value.Regulars));
            RollupCache[user.Id] = (DateTime.UtcNow.Add(RollupCacheTtl), result);
            return result;
        }
        finally
        {
            userLock.Release();
        }
    }

    /// <summary>
    /// Computes fresh 0-token continuing-series catch-up items (Season &gt; 0, unplayed regular episodes)
    /// for live merging into warm cached EveningFeed responses and weekly digests.
    /// </summary>
    public List<CatchUpEpisodeItem> BuildCatchUpNewEpisodes(
        Guid userId,
        PluginConfiguration config,
        IReadOnlyCollection<string>? requestExcludedTags = null,
        bool forceRefresh = false)
    {
        var hasCustomTags = requestExcludedTags is { Count: > 0 };
        if (!forceRefresh && !hasCustomTags && CatchUpCache.TryGetValue(userId, out var cachedCatchUp) && cachedCatchUp.ExpiresUtc > DateTime.UtcNow)
        {
            return cachedCatchUp.Data;
        }

        var user = _userManager.GetUserById(userId);
        if (user == null)
        {
            return new List<CatchUpEpisodeItem>();
        }

        var availableLibraries = GetUserLibraries(user, config);
        var selectedLibraries = ResolveLibrarySelection(
            availableLibraries,
            null,
            null,
            config.RecommendationIncludedLibraries,
            config.RecommendationExcludedLibraries);
        var dedupPatterns = SplitCsv(config.RecommendationDedupLibraries);
        var selectedIds = new HashSet<Guid>(selectedLibraries.Select(l => l.Id));
        var dedupLibraries = dedupPatterns.Count > 0
            ? availableLibraries
                .Where(l => !selectedIds.Contains(l.Id) && dedupPatterns.Any(p => l.Name.Contains(p, StringComparison.OrdinalIgnoreCase)))
                .ToList()
            : new List<RecommendationLibraryInfo>();

        var allScanLibraries = selectedLibraries.Concat(dedupLibraries)
            .Where(l => ProportionalLibraryWeighter.ClassifyLibrary(l.Name, l.CollectionType) != LibraryWeightMode.Excluded)
            .ToList();
        var episodeRollups = BuildEpisodeRollups(user, allScanLibraries);
        var excludedTags = BuildExcludedTagSet(config, requestExcludedTags is { Count: > 0 } ? string.Join(',', requestExcludedTags) : null);
        var miscPath = config.MiscStoragePath ?? "/data/z-misc";
        var nowOffset = DateTimeOffset.UtcNow;
        var seenSeries = new HashSet<Guid>();
        var continuingInputs = new List<(ContinuingSeriesInput Input, Series Series, EpisodeRollup Rollup, string LibraryName, bool IsAnime)>();

        foreach (var lib in allScanLibraries)
        {
            var query = new InternalItemsQuery(user)
            {
                ParentId = lib.Id,
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Recursive = true
            };

            foreach (var raw in _libraryManager.GetItemList(query))
            {
                if (raw is not Series series ||
                    !seenSeries.Add(series.Id) ||
                    string.IsNullOrWhiteSpace(series.Name) ||
                    (!string.IsNullOrWhiteSpace(series.Path) && series.Path.Contains(miscPath, StringComparison.OrdinalIgnoreCase)) ||
                    HasExcludedTag(series.Tags, excludedTags) ||
                    !episodeRollups.TryGetValue(series.Id, out var rollup) ||
                    rollup.RegularEpisodes.Count == 0)
                {
                    continue;
                }

                var ud = _userDataManager.GetUserData(user, series);
                var cleanName = TasteProfileHelpers.CleanDisplayTitle(series.Name);
                var genres = (series.Genres ?? Array.Empty<string>()).ToList();
                var tags = (series.Tags ?? Array.Empty<string>()).ToList();
                var isAnime = IsLikelyAnimeItem(series, genres, tags);
                var lastPlayed = ToUtcOffset(rollup.LastPlayed ?? ud?.LastPlayedDate);
                continuingInputs.Add((
                    BuildContinuingSeriesInput(cleanName, isAnime, ud?.IsFavorite == true, lastPlayed, rollup, tags, nowOffset),
                    series,
                    rollup,
                    lib.Name,
                    isAnime));
            }
        }

        var evaluated = EvaluateCatchUpEpisodes(continuingInputs, excludedTags, config);
        if (!hasCustomTags)
        {
            CatchUpCache[userId] = (DateTime.UtcNow.Add(RollupCacheTtl), evaluated);
        }

        return evaluated;
    }

    private static void ApplyLibraryWeights(
        UserTasteProfile profile,
        IEnumerable<(RecommendationLibraryInfo Lib, int WatchedEp, int WatchedMovies)> engagement)
    {
        var inputs = engagement
            .Select(e => new LibraryEngagementInput(e.Lib.Name, e.Lib.CollectionType, e.WatchedEp, e.WatchedMovies, e.Lib.Id.ToString("N")))
            .ToList();
        if (inputs.Count == 0)
        {
            return;
        }

        var weights = ProportionalLibraryWeighter.ComputeWeights(inputs);
        foreach (var w in weights)
        {
            if (w.Mode == LibraryWeightMode.Excluded)
            {
                continue;
            }

            profile.LibraryShares[w.Name] = Math.Round(w.EffectiveShare, 4);
            profile.LibraryModes[w.Name] = w.Mode;
            if (!string.IsNullOrWhiteSpace(w.LibraryId))
            {
                profile.LibraryShares[w.LibraryId] = Math.Round(w.EffectiveShare, 4);
                profile.LibraryModes[w.LibraryId] = w.Mode;
            }
        }
    }

    private static void ApplyWatchDepthSummary(
        UserTasteProfile profile,
        List<WatchHistoryEntry> watchHistory,
        IEnumerable<(RecommendationLibraryInfo Lib, int WatchedEp, int WatchedMovies)> engagement)
    {
        if (watchHistory.Count == 0)
        {
            return;
        }

        var libInputs = engagement
            .Select(e => new LibraryEngagementInput(e.Lib.Name, e.Lib.CollectionType, e.WatchedEp, e.WatchedMovies, e.Lib.Id.ToString("N")))
            .ToList();
        var summary = WatchDepthAnalyzer.Analyze(watchHistory, libraries: libInputs);

        profile.P25Year = summary.P25Year;
        profile.P75Year = summary.P75Year;
        profile.HasEraCurve = summary.HasEraCurve;
        if (!profile.MedianPreferredYear.HasValue && summary.MedianPreferredYear.HasValue)
        {
            profile.MedianPreferredYear = (int)Math.Round(summary.MedianPreferredYear.Value);
        }

        profile.MedianEpisodes = summary.MedianEpisodes;
        profile.AnimeMedianEpisodes = summary.AnimeMedianEpisodes;
        profile.LiveMedianEpisodes = summary.LiveMedianEpisodes;
        profile.HasLengthCurve = summary.HasLengthCurve;
    }

    private static ContinuingSeriesInput BuildContinuingSeriesInput(
        string title,
        bool isAnime,
        bool isFavorite,
        DateTimeOffset? lastPlayedUtc,
        EpisodeRollup rollup,
        IReadOnlyList<string> tags,
        DateTimeOffset nowUtc)
    {
        var playedRegulars = rollup.RegularEpisodes
            .Where(ep => ep.IsPlayed && ep.Season > 0 && ep.Episode > 0)
            .ToList();
        var maxPlayedSeason = playedRegulars.Count > 0 ? playedRegulars.Max(ep => ep.Season) : 0;
        var maxPlayedEpisode = playedRegulars.Count > 0
            ? playedRegulars.Where(ep => ep.Season == maxPlayedSeason).Max(ep => ep.Episode)
            : 0;

        var unplayedRegulars = rollup.RegularEpisodes
            .Where(ep => !ep.IsPlayed && ep.Season > 0 && ep.Episode > 0)
            .Select(ep =>
            {
                var premiereValid = ep.PremiereUtc.HasValue && ep.PremiereUtc.Value <= nowUtc;
                double? premieredDaysAgo = premiereValid ? (nowUtc - ep.PremiereUtc!.Value).TotalDays : null;
                var isNewSeason = maxPlayedSeason > 0 && ep.Season > maxPlayedSeason;
                var isAfterFrontier = maxPlayedSeason > 0 && ep.Season == maxPlayedSeason && ep.Episode > maxPlayedEpisode;
                // Anti-.strm re-sync rule: accept DateCreated for a brand-new unstarted season (even if an older S1 ep was watched later)
                // or for frontier episodes that genuinely arrived AFTER the series' lastPlayedUtc.
                var arrivedAfterLastPlay = lastPlayedUtc.HasValue && ep.AddedUtc.HasValue && ep.AddedUtc.Value > lastPlayedUtc.Value;
                var trustAdded = ep.AddedUtc.HasValue && (isNewSeason || (isAfterFrontier && arrivedAfterLastPlay));
                var addedDaysAgo = trustAdded ? (nowUtc - ep.AddedUtc!.Value).TotalDays : -1.0;
                return new EpisodeReleaseEntry(ep.Season, ep.Episode, addedDaysAgo, premieredDaysAgo);
            })
            .ToList();

        return new ContinuingSeriesInput
        {
            Title = title,
            IsAnime = isAnime,
            IsFavorite = isFavorite,
            LastPlayedDaysAgo = lastPlayedUtc.HasValue ? Math.Max(0.0, (nowUtc - lastPlayedUtc.Value).TotalDays) : null,
            PlayedRegularEpisodes = rollup.PlayedCount,
            TotalRegularEpisodes = rollup.TotalCount,
            MaxEpisodePlayCount = Math.Max(1, rollup.MaxPlayCount),
            NewRegularEpisodes = unplayedRegulars,
            Tags = tags
        };
    }

    private static List<CatchUpEpisodeItem> EvaluateCatchUpEpisodes(
        List<(ContinuingSeriesInput Input, Series Series, EpisodeRollup Rollup, string LibraryName, bool IsAnime)> candidates,
        IReadOnlySet<string> excludedTags,
        PluginConfiguration config)
    {
        var result = new List<CatchUpEpisodeItem>();
        var jfUrl = !string.IsNullOrWhiteSpace(config.NewsletterJellyfinUrl)
            ? config.NewsletterJellyfinUrl.TrimEnd('/')
            : config.PublicServerUrl?.TrimEnd('/');

        foreach (var (input, series, rollup, libraryName, isAnime) in candidates)
        {
            var match = ContinuingSeriesDetector.Evaluate(input, excludedTags);
            if (!match.IsEligible)
            {
                continue;
            }

            var playedRegs = rollup.RegularEpisodes.Where(ep => ep.IsPlayed && ep.Season > 0 && ep.Episode > 0).ToList();
            var maxPlayedS = playedRegs.Count > 0 ? playedRegs.Max(ep => ep.Season) : 0;
            var maxPlayedE = playedRegs.Count > 0 ? playedRegs.Where(ep => ep.Season == maxPlayedS).Max(ep => ep.Episode) : 0;
            var unplayedRegs = rollup.RegularEpisodes
                .Where(ep => !ep.IsPlayed && ep.Season > 0 && ep.Episode > 0)
                .OrderBy(ep => ep.Season)
                .ThenBy(ep => ep.Episode)
                .ToList();
            var nextEp = unplayedRegs.FirstOrDefault(ep =>
                    ep.Season > maxPlayedS || (ep.Season == maxPlayedS && ep.Episode > maxPlayedE))
                ?? unplayedRegs.FirstOrDefault();

            var latestEpUtc = rollup.RegularEpisodes
                .Where(ep => !ep.IsPlayed)
                .Select(ep => ep.AddedUtc ?? ep.PremiereUtc)
                .Where(d => d.HasValue)
                .OrderByDescending(d => d!.Value)
                .FirstOrDefault();

            var nextLabel = nextEp != null ? $"S{nextEp.Season:D2}E{nextEp.Episode:D2}" : string.Empty;
            var posterUrl = !string.IsNullOrWhiteSpace(jfUrl)
                ? $"{jfUrl}/Items/{series.Id:N}/Images/Primary?maxWidth=300&quality=90"
                : null;
            var mediaUrl = !string.IsNullOrWhiteSpace(jfUrl)
                ? $"{jfUrl}/web/#/details?id={(nextEp?.EpisodeId ?? series.Id):N}"
                : null;

            result.Add(new CatchUpEpisodeItem
            {
                SeriesId = series.Id,
                SeriesTitle = input.Title,
                NextEpisodeId = nextEp?.EpisodeId,
                NextEpisodeLabel = nextLabel,
                NextEpisodeTitle = nextEp?.Title ?? string.Empty,
                RuntimeMinutes = nextEp?.RuntimeMinutes,
                NewEpisodeCount = match.NewEpisodeCount,
                WindowDays = match.WindowDays,
                LibraryName = libraryName,
                Year = series.ProductionYear,
                Genres = (series.Genres ?? Array.Empty<string>()).ToList(),
                Rating = series.CommunityRating,
                PosterUrl = posterUrl,
                TmdbId = TryGetTmdbId(series),
                IsAnime = isAnime,
                Reason = match.Reason,
                MediaUrl = mediaUrl,
                LatestEpisodeUtc = latestEpUtc
            });
        }

        return result
            .OrderByDescending(c => c.LatestEpisodeUtc ?? DateTimeOffset.MinValue)
            .ThenByDescending(c => c.NewEpisodeCount)
            .ToList();
    }

    private static string ComputeProfileContentHash(UserTasteProfile profile)
    {
        var canonical = string.Join('|',
            profile.UserId.ToString("N"),
            profile.WatchedItemsCount,
            profile.CompletedHits.Count,
            profile.InProgressTitles.Count,
            profile.DroppedEarly.Count,
            profile.AnimeAffinityRatio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            profile.SeriesAffinityRatio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            string.Join(',', profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{kv.Key}:{kv.Value:0.#}")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal static bool IsFutureOrPlaceholderEpisode(Episode ep, DateTime nowUtc)
    {
        if (ep.PremiereDate.HasValue && ep.PremiereDate.Value.ToUniversalTime() > nowUtc)
        {
            return true;
        }

        var trimmed = (ep.Name ?? string.Empty).Trim();
        return string.Equals(trimmed, "TBA", StringComparison.OrdinalIgnoreCase)
               || string.Equals(trimmed, "TBD", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsLikelyAnimeItem(BaseItem item, IReadOnlyList<string> genres, IReadOnlyList<string> tags)
    {
        if (TasteProfileHelpers.IsLikelyAnime(genres, null, item.Path, null))
        {
            return true;
        }

        if (item.ProviderIds != null &&
            (item.ProviderIds.ContainsKey("AniList") ||
             item.ProviderIds.ContainsKey("AniDB") ||
             item.ProviderIds.ContainsKey("MyAnimeList") ||
             item.ProviderIds.ContainsKey("Kitsu")))
        {
            return true;
        }

        return tags.Any(t =>
            string.Equals(t, "anime", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "isekai", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "manga", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "light novel", StringComparison.OrdinalIgnoreCase));
    }

    private static DateTimeOffset? ToUtcOffset(DateTime? dt)
    {
        if (!dt.HasValue)
        {
            return null;
        }

        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => new DateTimeOffset(dt.Value, TimeSpan.Zero),
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => new DateTimeOffset(DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc))
        };
    }
}
