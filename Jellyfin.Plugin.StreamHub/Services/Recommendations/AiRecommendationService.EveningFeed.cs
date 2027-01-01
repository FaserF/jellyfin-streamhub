using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class AiRecommendationService
{
    /// <summary>
    /// Serves the unified 3-bucket Evening Feed (catch-up new episodes + local library picks + Seerr discovery picks)
    /// from <see cref="RecommendationCacheStore"/> with 0 live AI tokens when warm, live-merging fresh catch-up episodes
    /// and stripping newly watched or dismissed items.
    /// </summary>
    public async Task<EveningFeedResponse> GenerateEveningFeedAsync(
        EveningFeedRequest request,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        var count = Math.Clamp(request.Count > 0 ? request.Count : config.RecommendationDefaultCount, 1, 24);
        if (!string.IsNullOrWhiteSpace(request.Surface))
        {
            _cacheStore?.RecordFeatureAccess(request.UserId, request.Surface);
        }

        var presetDef = EveningPresetSelector.FindByKey(request.Preset) ?? EveningPresetSelector.GetPreset(EveningPresetId.All);
        var hasCustomFilters = HasNonDefaultFilterOverrides(request);
        var cacheEntry = _cacheStore?.GetUserEntry(request.UserId);
        var canUseWarmCache = request.UseCache
                              && !hasCustomFilters
                              && cacheEntry?.CachedEveningFeed != null
                              && (!request.ForceRefresh || (_cacheStore != null && !_cacheStore.CanForceRefresh(request.UserId)));

        var dismissed = _dismissalStore.GetDismissed(request.UserId);
        var dismissedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var franchisePatterns = FranchiseMatcher.BuildFranchisePatterns(dismissed);
        foreach (var d in dismissed)
        {
            AddExclusionKeys(dismissedSet, d.Title);
        }

        // Fast warm-cache path: skip expensive full BuildProfile EF scan while live-stripping watched & dismissed items.
        if (canUseWarmCache && cacheEntry?.CachedEveningFeed != null)
        {
            var cached = cacheEntry.CachedEveningFeed;
            var (watchedIds, watchedTitleKeys) = _tasteService.GetRecentlyWatchedKeys(request.UserId, config);
            bool IsLiveExcluded(RecommendationItem i) =>
                IsExcludedByTitleOrFranchise(i.Title, dismissedSet, franchisePatterns) ||
                (i.ItemId.HasValue && watchedIds.Contains(i.ItemId.Value)) ||
                watchedTitleKeys.Contains(RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(i.Title)));

            var fastCatchUp = request.IncludeCatchUpNewEpisodes
                ? (_tasteService.BuildCatchUpNewEpisodes(request.UserId, config, forceRefresh: request.ForceRefresh) is { Count: > 0 } live ? live : cached.CatchUpNewEpisodes)
                    .Where(c => !IsExcludedByTitleOrFranchise(c.SeriesTitle, dismissedSet, franchisePatterns))
                    .ToList()
                : new List<CatchUpEpisodeItem>();
            var filteredLocal = cached.LocalLibraryPicks
                .Where(i => !IsLiveExcluded(i))
                .ToList();
            var filteredSeerr = cached.SeerrDiscoveryPicks
                .Where(i => !IsLiveExcluded(i))
                .ToList();
            var fastFeed = new EveningFeedResponse
            {
                UserId = request.UserId,
                Username = !string.IsNullOrWhiteSpace(cacheEntry.Username) ? cacheEntry.Username : cached.Username,
                ActivePreset = presetDef.Key,
                AnalyzedLibraries = cached.AnalyzedLibraries,
                CatchUpNewEpisodes = fastCatchUp,
                LocalLibraryPicks = filteredLocal,
                SeerrDiscoveryPicks = filteredSeerr,
                TasteSummary = cached.TasteSummary,
                WeeklyDigest = cached.WeeklyDigest,
                ActivityTier = cacheEntry.ActivityTier,
                CacheHit = true,
                GeneratedAtUtc = cached.GeneratedAtUtc,
                NextEligibleRefreshUtc = cacheEntry.NextEligibleRefreshUtc,
                ModelUsed = $"{cached.ModelUsed} (cache)"
            };
            ApplyPresetsToFeed(fastFeed, presetDef, count);
            return fastFeed;
        }

        // Single BuildProfile + parallel local/Seerr generation for cold path (targets 24 diverse picks per bucket).
        var profile = _tasteService.BuildProfile(request.UserId, request.LibraryIds, config, request.LibraryNames, request.ExcludedTags);
        var excludeInProgress = request.ExcludeInProgress ?? config.RecommendationExcludeInProgress;
        var excludedSet = BuildExclusionSet(profile, dismissed, config, excludeInProgress);
        var internalTargetCount = hasCustomFilters ? count : Math.Max(count, 24);

        var freshCatchUp = request.IncludeCatchUpNewEpisodes
            ? profile.CatchUpNewEpisodes
                .Where(c => !IsExcludedByTitleOrFranchise(c.SeriesTitle, dismissedSet, franchisePatterns))
                .ToList()
            : new List<CatchUpEpisodeItem>();

        EveningFeedResponse baseFeed;
        {
            var localTask = GenerateInternalAsync(
                BuildChildRequest(request, internalTargetCount, localOnly: true, source: "local"),
                config,
                profile,
                cancellationToken);
            var seerrTask = GenerateInternalAsync(
                BuildChildRequest(request, internalTargetCount, localOnly: false, source: config.EnableAiRecommendations ? "hybrid" : "seerr"),
                config,
                profile,
                cancellationToken);
            await Task.WhenAll(localTask, seerrTask).ConfigureAwait(false);
            var localResp = await localTask.ConfigureAwait(false);
            var seerrResp = await seerrTask.ConfigureAwait(false);

            var localItems = localResp.Items.Where(i => !IsExcludedByTitleOrFranchise(i.Title, dismissedSet, franchisePatterns)).ToList();
            var seerrItems = seerrResp.Items
                .Where(i => !IsExcludedByTitleOrFranchise(i.Title, excludedSet, franchisePatterns) && !UserTasteProfileService.IsOwnedOrRated(profile, i.Title, i.TmdbId, i.MediaType))
                .ToList();
            var aiCalled = !string.IsNullOrWhiteSpace(seerrResp.ModelUsed) &&
                           !seerrResp.ModelUsed.Contains("fallback", StringComparison.OrdinalIgnoreCase) &&
                           !seerrResp.ModelUsed.Contains("disabled", StringComparison.OrdinalIgnoreCase) &&
                           !seerrResp.ModelUsed.Equals("tmdb-seerr", StringComparison.OrdinalIgnoreCase);

            var tier = cacheEntry?.ActivityTier ?? "Active";
            baseFeed = new EveningFeedResponse
            {
                UserId = profile.UserId,
                Username = profile.Username,
                ActivePreset = presetDef.Key,
                AnalyzedLibraries = profile.AnalyzedLibraries,
                CatchUpNewEpisodes = freshCatchUp,
                LocalLibraryPicks = localItems,
                SeerrDiscoveryPicks = seerrItems,
                TasteSummary = BuildTasteSummary(profile),
                ActivityTier = tier,
                CacheHit = false,
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                NextEligibleRefreshUtc = cacheEntry?.NextEligibleRefreshUtc,
                ModelUsed = seerrResp.ModelUsed
            };

            if (!hasCustomFilters && _cacheStore != null)
            {
                baseFeed.WeeklyDigest = BuildWeeklyDigestFromFeed(profile, baseFeed, request.Language ?? config.NewsletterLanguage);
                _cacheStore.SaveEveningFeed(
                    profile.UserId,
                    profile.Username,
                    baseFeed,
                    profile.ProfileContentHash,
                    profile.WatchedItemsCount,
                    dismissed.Count,
                    tier,
                    aiCalled,
                    wasForced: request.ForceRefresh);
            }
        }

        ApplyPresetsToFeed(baseFeed, presetDef, count);
        baseFeed.WeeklyDigest ??= BuildWeeklyDigestFromFeed(profile, baseFeed, request.Language ?? config.NewsletterLanguage);
        return baseFeed;
    }

    private static void ApplyPresetsToFeed(EveningFeedResponse baseFeed, EveningPreset presetDef, int count)
    {
        // Compute preset match counts & filter returned pick buckets with 0-token EveningPresetSelector.
        var allRanked = BuildRankedListForPresets(baseFeed.LocalLibraryPicks, baseFeed.SeerrDiscoveryPicks, baseFeed.CatchUpNewEpisodes);
        baseFeed.EveningPresets = EveningPresetSelector.Presets
            .Select(p => new EveningPresetDescriptor
            {
                Key = p.Key,
                Label = p.Label,
                MediaTypes = p.MediaTypes.ToList(),
                AnimeOnly = p.AnimeOnly,
                MaxEpisodeRuntimeMin = p.MaxEpisodeRuntimeMin,
                MinEpisodeCount = p.MinEpisodeCount,
                MinBayesianRating = p.MinBayesianRating,
                MatchCount = EveningPresetSelector.Filter(allRanked, p.Id).Count
            })
            .ToList();

        if (presetDef.Id != EveningPresetId.All)
        {
            baseFeed.LocalLibraryPicks = FilterByPreset(baseFeed.LocalLibraryPicks, presetDef.Id);
            baseFeed.SeerrDiscoveryPicks = FilterByPreset(baseFeed.SeerrDiscoveryPicks, presetDef.Id);
            if (presetDef.Id != EveningPresetId.CatchUpNew)
            {
                baseFeed.CatchUpNewEpisodes = baseFeed.CatchUpNewEpisodes
                    .Where(c => presetDef.MediaTypes.Contains("series", StringComparer.OrdinalIgnoreCase)
                                && (!presetDef.AnimeOnly || c.IsAnime)
                                && (!presetDef.MaxEpisodeRuntimeMin.HasValue || (c.RuntimeMinutes.HasValue && c.RuntimeMinutes.Value <= presetDef.MaxEpisodeRuntimeMin.Value)))
                    .ToList();
            }
        }

        if (count > 0)
        {
            baseFeed.LocalLibraryPicks = baseFeed.LocalLibraryPicks.Take(count).ToList();
            baseFeed.SeerrDiscoveryPicks = baseFeed.SeerrDiscoveryPicks.Take(count).ToList();
        }
    }

    /// <summary>
    /// Builds a 3-section <see cref="WeeklyDigestResponse"/> reusing cached recommendations when warm (0 extra AI tokens).
    /// </summary>
    public async Task<WeeklyDigestResponse> BuildWeeklyDigestAsync(
        Guid userId,
        PluginConfiguration config,
        string? language = null,
        bool useCache = true,
        CancellationToken cancellationToken = default)
    {
        var feed = await GenerateEveningFeedAsync(
            new EveningFeedRequest
            {
                UserId = userId,
                Preset = "all",
                Count = Math.Clamp(config.RecommendationDefaultCount, 6, 12),
                IncludeCatchUpNewEpisodes = true,
                UseCache = useCache,
                ForceRefresh = false,
                Surface = "newsletter",
                Language = language ?? config.NewsletterLanguage
            },
            config,
            cancellationToken).ConfigureAwait(false);

        return feed.WeeklyDigest ?? new WeeklyDigestResponse
        {
            UserId = feed.UserId,
            Username = feed.Username,
            Language = language ?? config.NewsletterLanguage,
            PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, config.NewsletterObservedDays)),
            PeriodEndUtc = DateTimeOffset.UtcNow,
            GeneratedAtUtc = feed.GeneratedAtUtc,
            CacheHit = feed.CacheHit,
            ActivityTier = feed.ActivityTier,
            NewEpisodesForYou = feed.CatchUpNewEpisodes,
            NewInJellyfinForYou = feed.LocalLibraryPicks,
            WeekendGemsAndSeerr = feed.SeerrDiscoveryPicks,
            TasteSummary = feed.TasteSummary
        };
    }

    private static WeeklyDigestResponse BuildWeeklyDigestFromFeed(UserTasteProfile profile, EveningFeedResponse feed, string? language)
        => new()
        {
            UserId = profile.UserId,
            Username = profile.Username,
            Language = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim().ToLowerInvariant(),
            PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-7),
            PeriodEndUtc = DateTimeOffset.UtcNow,
            GeneratedAtUtc = feed.GeneratedAtUtc,
            CacheHit = feed.CacheHit,
            ActivityTier = feed.ActivityTier,
            NewEpisodesForYou = feed.CatchUpNewEpisodes.Take(10).ToList(),
            NewInJellyfinForYou = feed.LocalLibraryPicks.Take(10).ToList(),
            WeekendGemsAndSeerr = feed.SeerrDiscoveryPicks.Take(10).ToList(),
            TasteSummary = feed.TasteSummary
        };

    private static RecommendationRequest BuildChildRequest(EveningFeedRequest req, int count, bool localOnly, string source)
        => new()
        {
            UserId = req.UserId,
            Count = count,
            MediaType = req.MediaType,
            Source = source,
            LocalOnly = localOnly,
            MinRating = req.MinRating,
            MinVoteCount = req.MinVoteCount,
            MinYear = req.MinYear,
            MaxYear = req.MaxYear,
            MinEpisodes = req.MinEpisodes,
            AudioPreference = req.AudioPreference,
            MoodPrompt = req.MoodPrompt,
            SeriesRatioPct = req.SeriesRatioPct,
            AnimeRatioPct = req.AnimeRatioPct,
            ExcludedTags = req.ExcludedTags,
            ExcludedGenres = req.ExcludedGenres,
            ExcludedLanguages = req.ExcludedLanguages,
            ExcludeInProgress = req.ExcludeInProgress,
            EnableEarlyDropPenalty = req.EnableEarlyDropPenalty,
            LibraryIds = req.LibraryIds,
            LibraryNames = req.LibraryNames,
            LocalLibraryIds = req.LocalLibraryIds,
            LocalLibraryNames = req.LocalLibraryNames,
            Preset = req.Preset,
            IncludeCatchUpNewEpisodes = req.IncludeCatchUpNewEpisodes,
            UseCache = false,
            ForceRefresh = req.ForceRefresh,
            Surface = string.Empty
        };

    private static List<RankedRecommendation> BuildRankedListForPresets(
        IEnumerable<RecommendationItem> local,
        IEnumerable<RecommendationItem> seerr,
        IEnumerable<CatchUpEpisodeItem> catchUp)
    {
        var list = new List<RankedRecommendation>();
        foreach (var item in local.Concat(seerr))
        {
            list.Add(ToRanked(item));
        }

        foreach (var c in catchUp)
        {
            var cand = new RecommendationCandidate
            {
                Title = c.SeriesTitle,
                MediaType = "series",
                Rating = c.Rating,
                Genres = c.Genres,
                IsAnime = c.IsAnime,
                EpisodeRuntimeMin = c.RuntimeMinutes,
                Year = c.Year,
                LibraryName = c.LibraryName,
                IsLocalLibrary = true,
                IsContinuingNewEpisodes = true,
                NewEpisodeCount = c.NewEpisodeCount
            };
            list.Add(new RankedRecommendation(cand, 0, TasteScorer.ComputeBayesianRating(c.Rating, 100), RecommendationGenreHelpers.NormalizeGenres(c.Genres), RecommendationGenreHelpers.NormalizeFranchiseKey(c.SeriesTitle)));
        }

        return list;
    }

    private static List<RecommendationItem> FilterByPreset(IEnumerable<RecommendationItem> items, EveningPresetId presetId)
    {
        var map = new Dictionary<RecommendationCandidate, RecommendationItem>(ReferenceEqualityComparer.Instance);
        var ranked = new List<RankedRecommendation>();
        foreach (var item in items)
        {
            var r = ToRanked(item);
            map[r.Candidate] = item;
            ranked.Add(r);
        }

        return EveningPresetSelector.Filter(ranked, presetId).Select(r => map[r.Candidate]).ToList();
    }

    private static RankedRecommendation ToRanked(RecommendationItem item)
    {
        var cand = new RecommendationCandidate
        {
            Title = item.Title,
            MediaType = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series",
            Rating = item.Rating,
            VoteCount = item.VoteCount ?? 0,
            Genres = item.Genres,
            OriginalLanguage = item.OriginalLanguage,
            HasOverview = !string.IsNullOrWhiteSpace(item.Reason),
            TmdbId = item.TmdbId,
            IsLocalLibrary = item.IsLocalLibrary,
            IsAnime = item.IsAnime,
            EpisodeCount = item.EpisodeCount,
            EpisodeRuntimeMin = item.RuntimeMinutes,
            Year = item.Year,
            LibraryName = item.LibraryName,
            IsContinuingNewEpisodes = item.IsContinuingNewEpisodes,
            NewEpisodeCount = item.NewEpisodeCount
        };
        return new RankedRecommendation(
            cand,
            item.MatchPercent ?? 0,
            TasteScorer.ComputeBayesianRating(item.Rating, item.VoteCount ?? 0),
            RecommendationGenreHelpers.NormalizeGenres(item.Genres),
            RecommendationGenreHelpers.NormalizeFranchiseKey(item.Title));
    }
}
