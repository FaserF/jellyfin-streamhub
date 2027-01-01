using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Builds a rich episode-aware user taste profile from Jellyfin's in-process library and user data managers.
/// </summary>
public partial class UserTasteProfileService
{
    private sealed record EngagedEntry(
        double Score, string Label, int? TmdbId, string MediaType, string RawTitle,
        bool IsAnime, bool IsEmptyShell, DateTime? LastPlayed, int? Year,
        IReadOnlyList<string> Genres, int? EpisodeCount = null,
        int MaxPlayCount = 1, int RewatchEpisodeCount = 0, int PlayedEpisodes = 0);

    private sealed record EpisodeMeta(
        Guid EpisodeId, int Season, int Episode, string Title,
        int? RuntimeMinutes, DateTimeOffset? AddedUtc, DateTimeOffset? PremiereUtc, bool IsPlayed);

    private sealed record EpisodeRollup(
        int PlayedCount, int TotalCount, int MaxPlayCount, int RewatchEpisodeCount,
        DateTime? LastPlayed, bool HasPartial, IReadOnlyList<EpisodeMeta> RegularEpisodes);

    private sealed record DroppedEntry(string Label, string RawTitle, IReadOnlyList<string> Genres);

    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly UnifiedRatingReader? _ratingReader;
    private readonly ILogger<UserTasteProfileService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserTasteProfileService"/> class.
    /// </summary>
    public UserTasteProfileService(
        IUserManager userManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        ILogger<UserTasteProfileService> logger,
        UnifiedRatingReader? ratingReader = null)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _logger = logger;
        _ratingReader = ratingReader;
    }

    /// <summary>
    /// Returns all Jellyfin users along with their visible libraries and default selection flags.
    /// </summary>
    public List<RecommendationUserInfo> GetUsersWithLibraries(PluginConfiguration config)
    {
        var result = new List<RecommendationUserInfo>();
        foreach (var user in _userManager.GetUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(new RecommendationUserInfo
            {
                Id = user.Id,
                Name = user.Username,
                IsHidden = user.HasPermission(PermissionKind.IsHidden),
                IsDisabled = user.HasPermission(PermissionKind.IsDisabled),
                Libraries = GetUserLibraries(user, config)
            });
        }

        return result;
    }

    /// <summary>
    /// Extracts completed hits, active in-progress shows, early drops, genre weights, anime ratio,
    /// balanced TMDb seeds, and owned titles for a user across selected and deduplication libraries.
    /// </summary>
    public UserTasteProfile BuildProfile(
        Guid userId,
        IReadOnlyCollection<Guid>? requestedLibraryIds,
        PluginConfiguration config,
        IReadOnlyCollection<string>? requestedLibraryNames = null,
        string? requestExcludedTags = null)
    {
        var user = _userManager.GetUserById(userId)
            ?? throw new KeyNotFoundException($"Jellyfin user {userId} not found.");

        var availableLibraries = GetUserLibraries(user, config);
        var selectedLibraries = ResolveLibrarySelection(
            availableLibraries,
            requestedLibraryIds,
            requestedLibraryNames,
            config.RecommendationIncludedLibraries,
            config.RecommendationExcludedLibraries);

        var profile = new UserTasteProfile
        {
            UserId = user.Id,
            Username = user.Username,
            AnalyzedLibraries = selectedLibraries.Select(l => l.Name).ToList()
        };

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
        foreach (var (seriesId, rollup) in episodeRollups)
        {
            profile.SeriesEpisodeCounts[seriesId] = rollup.TotalCount;
        }

        var hits = new List<EngagedEntry>();
        var inProgress = new List<(DateTime? LastPlayed, string Label)>();
        var drops = new List<DroppedEntry>();
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var priorityOwned = new List<(double Priority, string Title)>();
        var watchHistory = new List<WatchHistoryEntry>();
        var explicitRatings = _ratingReader?.ReadForUser(user.Id) ?? UserExplicitRatings.Empty;
        var langCounts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var langTaggedWatches = 0;
        var peopleWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var continuingInputs = new List<(ContinuingSeriesInput Input, Series Series, EpisodeRollup Rollup, string LibraryName, bool IsAnime)>();
        var libEngagement = allScanLibraries.ToDictionary(
            l => l.Id,
            l => (Lib: l, WatchedEp: 0, WatchedMovies: 0));
        var seenItemIds = new HashSet<Guid>();
        var nowUtc = DateTime.UtcNow;
        var nowOffset = DateTimeOffset.UtcNow;
        DateTimeOffset? lastPlaybackUtc = null;
        var watchedItemsCount = 0;

        var excludedTags = BuildExcludedTagSet(config, requestExcludedTags);
        var miscPath = config.MiscStoragePath ?? "/data/z-misc";

        foreach (var lib in allScanLibraries)
        {
            var libMode = ProportionalLibraryWeighter.ClassifyLibrary(lib.Name, lib.CollectionType);
            var isPrimaryLib = selectedIds.Contains(lib.Id) && libMode == LibraryWeightMode.Primary;
            var query = new InternalItemsQuery(user)
            {
                ParentId = lib.Id,
                IncludeItemTypes = new[] { BaseItemKind.Series, BaseItemKind.Movie },
                Recursive = true
            };

            foreach (var item in _libraryManager.GetItemList(query))
            {
                if (!seenItemIds.Add(item.Id) ||
                    string.IsNullOrWhiteSpace(item.Name) ||
                    (!string.IsNullOrWhiteSpace(item.Path) && item.Path.Contains(miscPath, StringComparison.OrdinalIgnoreCase)) ||
                    HasExcludedTag(item.Tags, excludedTags))
                {
                    continue;
                }

                var cleanName = TasteProfileHelpers.CleanDisplayTitle(item.Name);
                if (string.IsNullOrWhiteSpace(cleanName))
                {
                    continue;
                }

                var isMovie = item.GetBaseItemKind() == BaseItemKind.Movie;
                if (isMovie && (!string.IsNullOrWhiteSpace(item.Path) && item.Path.StartsWith("/config/data/data", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var itemMediaType = isMovie ? "movie" : "tv";
                var tmdbId = TryGetTmdbId(item);
                var genres = (item.Genres ?? Array.Empty<string>()).ToList();
                var tags = (item.Tags ?? Array.Empty<string>()).ToList();
                var isAnime = IsLikelyAnimeItem(item, genres, tags);
                var label = item.ProductionYear.HasValue ? $"{cleanName} ({item.ProductionYear.Value})" : cleanName;

                if (!isMovie)
                {
                    episodeRollups.TryGetValue(item.Id, out var checkRollup);
                    var playableRegulars = checkRollup?.TotalCount ?? 0;
                    // Ignore 0-episode federated empty shells completely so they don't pollute taste or block Seerr hydration.
                    if (playableRegulars <= 0)
                    {
                        continue;
                    }
                }

                owned.Add(cleanName);
                RegisterOwnedKeys(profile, cleanName, itemMediaType, tmdbId);
                var itemLang = TryInferItemLanguage(item);
                var ratingBonus = (item.CommunityRating ?? 0) * 1.5;
                var localBonus = libMode == LibraryWeightMode.Primary ? 5.0 : 0.0;
                priorityOwned.Add((ratingBonus + localBonus, cleanName));

                var userData = _userDataManager.GetUserData(user, item);
                var explicitScore = explicitRatings.ResolveRating(item.Id, tmdbId, itemMediaType, cleanName);

                if (isMovie)
                {
                    var movieLast = ToUtcOffset(userData?.LastPlayedDate);
                    if (movieLast.HasValue && (!lastPlaybackUtc.HasValue || movieLast.Value > lastPlaybackUtc.Value))
                    {
                        lastPlaybackUtc = movieLast;
                    }

                    if (userData != null && (userData.Played || userData.PlayCount > 0))
                    {
                        watchedItemsCount += Math.Max(1, userData.PlayCount);
                        if (libEngagement.TryGetValue(lib.Id, out var acc))
                        {
                            libEngagement[lib.Id] = (acc.Lib, acc.WatchedEp, acc.WatchedMovies + Math.Max(1, userData.PlayCount));
                        }

                        RecordLanguageSignal(langCounts, ref langTaggedWatches, itemLang, Math.Max(1, userData.PlayCount));
                        RecordFavoritePeople(peopleWeights, item, userData.IsFavorite ? 2.5 : 1.0);
                    }
                    else if (explicitScore >= TasteScorer.ExplicitRatingPositiveThreshold)
                    {
                        RecordLanguageSignal(langCounts, ref langTaggedWatches, itemLang, 1.0);
                        RecordFavoritePeople(peopleWeights, item, 2.0);
                    }

                    ClassifyMovie(userData, isPrimaryLib, nowUtc, label, tmdbId, itemMediaType, cleanName, isAnime, item.ProductionYear, genres, hits, drops);
                    watchHistory.Add(new WatchHistoryEntry
                    {
                        Title = cleanName,
                        MediaType = "movie",
                        IsAnime = isAnime,
                        IsFavorite = userData?.IsFavorite == true,
                        IsCompleted = userData?.Played == true,
                        PlayCount = userData?.PlayCount ?? 0,
                        DaysSinceLastPlayed = movieLast.HasValue ? Math.Max(0.0, (nowOffset - movieLast.Value).TotalDays) : null,
                        HasPartialPlayback = userData?.PlaybackPositionTicks > 0 && userData.Played != true,
                        Year = item.ProductionYear,
                        Genres = genres,
                        Tags = tags,
                        LibraryId = lib.Id.ToString("N"),
                        LibraryName = lib.Name,
                        LibraryCollectionType = lib.CollectionType,
                        OriginalLanguage = itemLang
                    });
                }
                else
                {
                    episodeRollups.TryGetValue(item.Id, out var rollup);
                    var seriesLast = ToUtcOffset(rollup?.LastPlayed ?? userData?.LastPlayedDate);
                    if (seriesLast.HasValue && (!lastPlaybackUtc.HasValue || seriesLast.Value > lastPlaybackUtc.Value))
                    {
                        lastPlaybackUtc = seriesLast;
                    }

                    if (rollup != null)
                    {
                        watchedItemsCount += rollup.PlayedCount;
                        if (libEngagement.TryGetValue(lib.Id, out var acc))
                        {
                            libEngagement[lib.Id] = (acc.Lib, acc.WatchedEp + rollup.PlayedCount, acc.WatchedMovies);
                        }

                        if (rollup.PlayedCount > 0)
                        {
                            RecordLanguageSignal(langCounts, ref langTaggedWatches, itemLang, Math.Min(rollup.PlayedCount, 12));
                            RecordFavoritePeople(peopleWeights, item, userData?.IsFavorite == true ? 3.0 : 1.5);
                        }
                    }

                    ClassifySeries(item.Id, userData, rollup, isPrimaryLib, nowUtc, label, tmdbId, itemMediaType, cleanName, isAnime, item.ProductionYear, genres, profile.StartedSeriesIds, hits, inProgress, drops);

                    watchHistory.Add(new WatchHistoryEntry
                    {
                        Title = cleanName,
                        MediaType = "series",
                        IsAnime = isAnime,
                        IsFavorite = userData?.IsFavorite == true,
                        IsCompleted = userData?.Played == true || (rollup != null && rollup.TotalCount > 0 && rollup.PlayedCount >= rollup.TotalCount),
                        PlayCount = userData?.PlayCount ?? 0,
                        PlayedEpisodes = rollup?.PlayedCount ?? 0,
                        TotalEpisodes = rollup?.TotalCount ?? 0,
                        MaxPlayCount = rollup?.MaxPlayCount ?? 1,
                        RewatchEpisodeCount = rollup?.RewatchEpisodeCount ?? 0,
                        DaysSinceLastPlayed = seriesLast.HasValue ? Math.Max(0.0, (nowOffset - seriesLast.Value).TotalDays) : null,
                        HasPartialPlayback = (rollup?.HasPartial == true) || (userData?.PlaybackPositionTicks > 0 && userData.Played != true),
                        Year = item.ProductionYear,
                        Genres = genres,
                        Tags = tags,
                        LibraryId = lib.Id.ToString("N"),
                        LibraryName = lib.Name,
                        LibraryCollectionType = lib.CollectionType,
                        OriginalLanguage = itemLang
                    });

                    if (item is Series seriesEntity && rollup != null && rollup.RegularEpisodes.Count > 0)
                    {
                        continuingInputs.Add((
                            BuildContinuingSeriesInput(cleanName, isAnime, userData?.IsFavorite == true, seriesLast, rollup, tags, nowOffset),
                            seriesEntity,
                            rollup,
                            lib.Name,
                            isAnime));
                    }
                }
            }
        }

        profile.LastPlaybackUtc = lastPlaybackUtc;
        profile.WatchedItemsCount = watchedItemsCount;
        ApplyLibraryWeights(profile, libEngagement.Values);
        PopulateAggregates(profile, hits, inProgress, drops, owned, priorityOwned);
        ApplyExplicitRatings(profile, explicitRatings, hits);
        ApplyLanguageAffinity(profile, langCounts, langTaggedWatches);
        profile.FavoritePeople = peopleWeights.OrderByDescending(kv => kv.Value).Take(30).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ApplyWatchDepthSummary(profile, watchHistory, libEngagement.Values);
        profile.CatchUpNewEpisodes = EvaluateCatchUpEpisodes(continuingInputs, excludedTags, config);
        profile.ProfileContentHash = ComputeProfileContentHash(profile);

        _logger.LogInformation(
            "Built taste profile for {User}: {Libs} libs, {Hits} hits ({RealSeeds} seeds), {InProg} in-progress, {Drops} drops, {Owned} owned, animeRatio={AnimeRatio:0.00}, seriesRatio={SeriesRatio:0.00}",
            profile.Username,
            profile.AnalyzedLibraries.Count,
            profile.CompletedHits.Count,
            profile.SeedTmdbItems.Count,
            profile.InProgressTitles.Count,
            profile.DroppedEarly.Count,
            profile.AllOwnedTitles.Count,
            profile.AnimeAffinityRatio,
            profile.SeriesAffinityRatio);

        return profile;
    }

    /// <summary>
    /// Returns unwatched/unstarted movies and series from the selected local Jellyfin libraries.
    /// </summary>
    public List<LocalMediaCandidate> GetUnwatchedLocalCandidates(
        Guid userId,
        IReadOnlyCollection<Guid>? localLibraryIds,
        IReadOnlyCollection<string>? localLibraryNames,
        string mediaType,
        PluginConfiguration config,
        HashSet<Guid>? startedSeriesIds = null,
        IReadOnlyDictionary<Guid, int>? seriesEpisodeCounts = null,
        string? requestExcludedTags = null,
        bool excludeInProgress = true)
    {
        var user = _userManager.GetUserById(userId)
            ?? throw new KeyNotFoundException($"Jellyfin user {userId} not found.");

        var availableLibraries = GetUserLibraries(user, config);
        var selectedLibraries = ResolveLibrarySelection(
            availableLibraries,
            localLibraryIds,
            localLibraryNames,
            config.RecommendationLocalIncludedLibraries,
            config.RecommendationLocalExcludedLibraries);

        var includeMovies = mediaType is "mix_all" or "movies" or "anime_movies" or "anime_mix";
        var includeSeries = mediaType is "mix_all" or "series" or "anime_series" or "anime_mix" or "mix";
        var itemTypes = new List<BaseItemKind>();
        if (includeSeries)
        {
            itemTypes.Add(BaseItemKind.Series);
        }

        if (includeMovies)
        {
            itemTypes.Add(BaseItemKind.Movie);
        }

        if (itemTypes.Count == 0)
        {
            itemTypes.Add(BaseItemKind.Series);
            itemTypes.Add(BaseItemKind.Movie);
        }

        var excludedTags = BuildExcludedTagSet(config, requestExcludedTags);
        var miscPath = config.MiscStoragePath ?? "/data/z-misc";
        var candidates = new List<LocalMediaCandidate>();
        var seenIds = new HashSet<Guid>();

        foreach (var lib in selectedLibraries)
        {
            var libMode = ProportionalLibraryWeighter.ClassifyLibrary(lib.Name, lib.CollectionType);
            if (libMode == LibraryWeightMode.Excluded)
            {
                continue;
            }

            var isLocal = libMode == LibraryWeightMode.Primary;
            var query = new InternalItemsQuery(user)
            {
                ParentId = lib.Id,
                IncludeItemTypes = itemTypes.ToArray(),
                Recursive = true
            };

            foreach (var item in _libraryManager.GetItemList(query))
            {
                if (!seenIds.Add(item.Id) ||
                    string.IsNullOrWhiteSpace(item.Name) ||
                    TasteProfileHelpers.IsJunkTitle(item.Name) ||
                    (!string.IsNullOrWhiteSpace(item.Path) && item.Path.StartsWith("/config/data/data", StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(item.Path) && item.Path.Contains(miscPath, StringComparison.OrdinalIgnoreCase)) ||
                    HasExcludedTag(item.Tags, excludedTags))
                {
                    continue;
                }

                // Skip federated ghost BoxSet containers masquerading inside movie libraries.
                if (item.GetBaseItemKind() is not (BaseItemKind.Movie or BaseItemKind.Series))
                {
                    continue;
                }

                var userData = _userDataManager.GetUserData(user, item);
                if (userData != null && (userData.Played || userData.PlayCount > 0))
                {
                    continue;
                }

                var isSeries = item.GetBaseItemKind() == BaseItemKind.Series;
                if (excludeInProgress)
                {
                    if (startedSeriesIds != null && startedSeriesIds.Contains(item.Id))
                    {
                        continue;
                    }

                    if (!isSeries && userData != null && userData.PlaybackPositionTicks > 0)
                    {
                        continue;
                    }
                }

                if (!isSeries && !string.IsNullOrWhiteSpace(item.Path) && item.Path.StartsWith("/config/data/data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var cleanName = TasteProfileHelpers.CleanDisplayTitle(item.Name);
                var genres = (item.Genres ?? Array.Empty<string>()).ToList();
                var tags = (item.Tags ?? Array.Empty<string>()).ToList();
                int? episodeCount = isSeries && seriesEpisodeCounts != null && seriesEpisodeCounts.TryGetValue(item.Id, out var ec) && ec > 0
                    ? ec
                    : null;
                // Keep 0-episode federated empty shells and broken 1-episode series stubs OUT of local recommendation candidates.
                if (isSeries && (episodeCount is null or <= 0 ||
                    (episodeCount == 1 && !tags.Any(t => t.Contains("ova", StringComparison.OrdinalIgnoreCase) || t.Contains("miniseries", StringComparison.OrdinalIgnoreCase)))))
                {
                    continue;
                }

                int? runtimeMin = item.RunTimeTicks.HasValue && item.RunTimeTicks.Value > 0
                    ? (int)Math.Max(1, Math.Round(TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalMinutes))
                    : null;

                candidates.Add(new LocalMediaCandidate
                {
                    ItemId = item.Id,
                    Title = cleanName,
                    Year = item.ProductionYear,
                    MediaType = isSeries ? "tv" : "movie",
                    LibraryId = lib.Id.ToString("N"),
                    LibraryName = lib.Name,
                    Genres = genres,
                    Tags = tags,
                    OriginalLanguage = TryInferItemLanguage(item),
                    CommunityRating = item.CommunityRating,
                    Overview = item.Overview ?? string.Empty,
                    TmdbId = TryGetTmdbId(item),
                    EpisodeCount = episodeCount,
                    EpisodeRuntimeMin = runtimeMin,
                    IsAnime = IsLikelyAnimeItem(item, genres, tags),
                    IsLocalLibrary = isLocal
                });
            }
        }

        return candidates;
    }
}
