using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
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
        double Score,
        string Label,
        int? TmdbId,
        string MediaType,
        string RawTitle,
        bool IsAnime,
        bool IsEmptyShell,
        DateTime? LastPlayed,
        int? Year,
        IReadOnlyList<string> Genres);

    private sealed record EpisodeRollup(int PlayedCount, int TotalCount, DateTime? LastPlayed, bool HasPartial);

    private sealed record DroppedEntry(string Label, string RawTitle, IReadOnlyList<string> Genres);

    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<UserTasteProfileService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserTasteProfileService"/> class.
    /// </summary>
    public UserTasteProfileService(
        IUserManager userManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        ILogger<UserTasteProfileService> logger)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _logger = logger;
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

        var allScanLibraries = selectedLibraries.Concat(dedupLibraries).ToList();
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
        var seenItemIds = new HashSet<Guid>();
        var nowUtc = DateTime.UtcNow;

        var excludedTags = BuildExcludedTagSet(config, requestExcludedTags);
        var miscPath = config.MiscStoragePath ?? "/data/z-misc";

        foreach (var lib in allScanLibraries)
        {
            var isPrimaryLib = selectedIds.Contains(lib.Id);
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

                owned.Add(cleanName);
                var ratingBonus = (item.CommunityRating ?? 0) * 1.5;
                var localBonus = lib.Name.Contains("Silo", StringComparison.OrdinalIgnoreCase) ? 0.0 : 5.0;
                priorityOwned.Add((ratingBonus + localBonus, cleanName));

                var userData = _userDataManager.GetUserData(user, item);
                var isMovie = item.GetBaseItemKind() == BaseItemKind.Movie;
                var itemMediaType = isMovie ? "movie" : "tv";
                var tmdbId = TryGetTmdbId(item);
                var genres = (item.Genres ?? Array.Empty<string>()).ToList();
                var isAnime = TasteProfileHelpers.IsLikelyAnime(genres, null, item.Path, null);
                var label = item.ProductionYear.HasValue ? $"{cleanName} ({item.ProductionYear.Value})" : cleanName;

                if (isMovie)
                {
                    ClassifyMovie(userData, isPrimaryLib, nowUtc, label, tmdbId, itemMediaType, cleanName, isAnime, item.ProductionYear, genres, hits, drops);
                }
                else
                {
                    episodeRollups.TryGetValue(item.Id, out var rollup);
                    ClassifySeries(item.Id, userData, rollup, isPrimaryLib, nowUtc, label, tmdbId, itemMediaType, cleanName, isAnime, item.ProductionYear, genres, profile.StartedSeriesIds, hits, inProgress, drops);
                }
            }
        }

        PopulateAggregates(profile, hits, inProgress, drops, owned, priorityOwned);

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

    private Dictionary<Guid, EpisodeRollup> BuildEpisodeRollups(
        Jellyfin.Database.Implementations.Entities.User user,
        IReadOnlyList<RecommendationLibraryInfo> libraries)
    {
        var acc = new Dictionary<Guid, (int Played, int Total, DateTime? LastPlayed, bool HasPartial)>();
        var seenEpisodeIds = new HashSet<Guid>();

        foreach (var lib in libraries)
        {
            var epQuery = new InternalItemsQuery(user)
            {
                ParentId = lib.Id,
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true
            };

            foreach (var raw in _libraryManager.GetItemList(epQuery))
            {
                if (raw is not Episode ep || !seenEpisodeIds.Add(ep.Id) || ep.SeriesId == Guid.Empty)
                {
                    continue;
                }

                acc.TryGetValue(ep.SeriesId, out var cur);
                var ud = _userDataManager.GetUserData(user, ep);
                var playedInc = ud != null && (ud.Played || ud.PlayCount > 0) ? 1 : 0;
                var partial = cur.HasPartial || (ud != null && ud.PlaybackPositionTicks > 0 && playedInc == 0);
                var last = cur.LastPlayed;
                if (ud?.LastPlayedDate != null && (last == null || ud.LastPlayedDate > last))
                {
                    last = ud.LastPlayedDate;
                }

                acc[ep.SeriesId] = (cur.Played + playedInc, cur.Total + 1, last, partial);
            }
        }

        return acc.ToDictionary(kv => kv.Key, kv => new EpisodeRollup(kv.Value.Played, kv.Value.Total, kv.Value.LastPlayed, kv.Value.HasPartial));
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
            var isLocal = !lib.Name.Contains("Silo", StringComparison.OrdinalIgnoreCase) &&
                          !lib.Name.Contains("Emby", StringComparison.OrdinalIgnoreCase);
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
                    (!string.IsNullOrWhiteSpace(item.Path) && item.Path.Contains(miscPath, StringComparison.OrdinalIgnoreCase)) ||
                    HasExcludedTag(item.Tags, excludedTags))
                {
                    continue;
                }

                var userData = _userDataManager.GetUserData(user, item);
                if (userData != null && (userData.Played || userData.PlayCount > 0))
                {
                    continue;
                }

                if (excludeInProgress)
                {
                    if (startedSeriesIds != null && startedSeriesIds.Contains(item.Id))
                    {
                        continue;
                    }

                    if (userData != null && userData.PlaybackPositionTicks > 0)
                    {
                        continue;
                    }
                }

                var cleanName = TasteProfileHelpers.CleanDisplayTitle(item.Name);
                var genres = (item.Genres ?? Array.Empty<string>()).ToList();
                var isSeries = item.GetBaseItemKind() == BaseItemKind.Series;
                int? episodeCount = isSeries && seriesEpisodeCounts != null && seriesEpisodeCounts.TryGetValue(item.Id, out var ec) && ec > 0
                    ? ec
                    : null;

                candidates.Add(new LocalMediaCandidate
                {
                    ItemId = item.Id,
                    Title = cleanName,
                    Year = item.ProductionYear,
                    MediaType = isSeries ? "tv" : "movie",
                    LibraryName = lib.Name,
                    Genres = genres,
                    CommunityRating = item.CommunityRating,
                    Overview = item.Overview ?? string.Empty,
                    TmdbId = TryGetTmdbId(item),
                    EpisodeCount = episodeCount,
                    IsAnime = TasteProfileHelpers.IsLikelyAnime(genres, null, item.Path, null),
                    IsLocalLibrary = isLocal
                });
            }
        }

        return candidates;
    }
}
