using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class UserTasteProfileService
{
    /// <summary>
    /// Builds a case-insensitive tag exclusion set combining MiscItemTag, global RecommendationExcludedTags, and optional request overrides.
    /// </summary>
    public static HashSet<string> BuildExcludedTagSet(PluginConfiguration config, string? requestExcludedTags = null)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var miscTag = config.MiscItemTag ?? "hidden-user";
        if (!string.IsNullOrWhiteSpace(miscTag))
        {
            tags.Add(miscTag.Trim());
        }

        foreach (var t in SplitCsv(config.RecommendationExcludedTags))
        {
            tags.Add(t);
        }

        foreach (var t in SplitCsv(requestExcludedTags))
        {
            tags.Add(t);
        }

        return tags;
    }

    /// <summary>
    /// Returns true if any tag on the item matches the excluded tag set (case-insensitive).
    /// </summary>
    public static bool HasExcludedTag(IReadOnlyCollection<string>? itemTags, IReadOnlySet<string> excludedTags)
    {
        if (itemTags == null || itemTags.Count == 0 || excludedTags.Count == 0)
        {
            return false;
        }

        foreach (var tag in itemTags)
        {
            if (!string.IsNullOrWhiteSpace(tag) && excludedTags.Contains(tag.Trim()))
            {
                return true;
            }
        }

        return false;
    }

    private static void ClassifyMovie(
        UserItemData? userData,
        bool isPrimaryLib,
        DateTime nowUtc,
        string label,
        int? tmdbId,
        string itemMediaType,
        string cleanName,
        bool isAnime,
        int? year,
        IReadOnlyList<string> genres,
        List<EngagedEntry> hits,
        List<DroppedEntry> drops)
    {
        if (userData == null)
        {
            return;
        }

        if (userData.IsFavorite || userData.Played || userData.PlayCount > 0)
        {
            var recencyBoost = ComputeRecencyBoost(userData.LastPlayedDate, nowUtc);
            var score = (userData.IsFavorite ? 100 : 0) + (Math.Min(userData.PlayCount, 6) * 12) + (userData.Played ? 25 : 0) + recencyBoost + (isPrimaryLib ? 5 : 0);
            hits.Add(new EngagedEntry(
                score,
                userData.PlayCount > 1 ? $"{label} [x{userData.PlayCount}]" : label,
                tmdbId,
                itemMediaType,
                cleanName,
                isAnime,
                IsEmptyShell: false,
                userData.LastPlayedDate,
                year,
                genres,
                MaxPlayCount: Math.Max(1, userData.PlayCount)));
        }
        else if (userData.PlaybackPositionTicks > 0)
        {
            drops.Add(new DroppedEntry(label, cleanName, genres));
        }
    }

    private static void ClassifySeries(
        Guid seriesId,
        UserItemData? userData,
        EpisodeRollup? rollup,
        bool isPrimaryLib,
        DateTime nowUtc,
        string label,
        int? tmdbId,
        string itemMediaType,
        string cleanName,
        bool isAnime,
        int? year,
        IReadOnlyList<string> genres,
        HashSet<Guid> startedSeriesIds,
        List<EngagedEntry> hits,
        List<(DateTime? LastPlayed, string Label)> inProgress,
        List<DroppedEntry> drops)
    {
        var playedEp = rollup?.PlayedCount ?? 0;
        var totalEp = rollup?.TotalCount ?? 0;
        var maxPlay = rollup?.MaxPlayCount ?? 1;
        var rewatchEps = rollup?.RewatchEpisodeCount ?? 0;
        var lastEpPlayed = rollup?.LastPlayed ?? userData?.LastPlayedDate;
        var seriesPlayed = userData?.Played == true;
        var seriesFav = userData?.IsFavorite == true;
        var isEmptyShell = totalEp == 0 && playedEp == 0;

        if (playedEp > 0 || seriesPlayed || rollup?.HasPartial == true || userData?.PlaybackPositionTicks > 0)
        {
            startedSeriesIds.Add(seriesId);
        }

        var isRecent = lastEpPlayed.HasValue && (nowUtc - lastEpPlayed.Value).TotalDays <= 45;
        var completionRatio = totalEp > 0 ? (double)playedEp / totalEp : 0.0;

        if (seriesFav || playedEp >= 5 || (playedEp >= 3 && completionRatio >= 0.45) || (seriesPlayed && !isEmptyShell))
        {
            var recencyBoost = ComputeRecencyBoost(lastEpPlayed, nowUtc);
            var depthBonus = Math.Min(playedEp, 80) * 0.6;
            var rewatchBonus = FaserF.Jellyfin.Common.Recommendations.WatchDepthAnalyzer.ComputeSeriesRewatchBonus(maxPlay, rewatchEps);
            var score = (seriesFav ? 100 : 0) + (seriesPlayed ? 35 : 0) + depthBonus + rewatchBonus + (completionRatio * 25.0) + recencyBoost + (isPrimaryLib ? 5 : 0);
            var displayLabel = totalEp > 0 && playedEp > 0 ? $"{label} [{playedEp}/{totalEp} Ep.]" : label;
            hits.Add(new EngagedEntry(score, displayLabel, tmdbId, itemMediaType, cleanName, isAnime, IsEmptyShell: false, lastEpPlayed, year, genres, totalEp > 0 ? totalEp : null, maxPlay, rewatchEps, playedEp));

            if (playedEp > 0 && totalEp > playedEp && isRecent)
            {
                inProgress.Add((lastEpPlayed, displayLabel));
            }
        }
        else if (playedEp is >= 3 and < 5 || (playedEp > 0 && isRecent))
        {
            inProgress.Add((lastEpPlayed, $"{label} [{playedEp}/{totalEp} Ep.]"));
        }
        else if ((playedEp is 1 or 2 && totalEp >= 6 && !isRecent) ||
                 (playedEp == 0 && (rollup?.HasPartial == true || userData?.PlaybackPositionTicks > 0) && !isRecent))
        {
            drops.Add(new DroppedEntry(totalEp > 0 ? $"{label} [{playedEp}/{totalEp} Ep.]" : label, cleanName, genres));
        }
        else if (seriesPlayed && isEmptyShell)
        {
            // Federated/synced 0/0 shell: low-weight taste/exclusion signal, never dominates top seeds.
            hits.Add(new EngagedEntry(12.0, label, tmdbId, itemMediaType, cleanName, isAnime, IsEmptyShell: true, lastEpPlayed, year, genres));
        }
    }

    private static void PopulateAggregates(
        UserTasteProfile profile,
        List<EngagedEntry> hits,
        List<(DateTime? LastPlayed, string Label)> inProgress,
        List<DroppedEntry> drops,
        HashSet<string> owned,
        List<(double Priority, string Title)> priorityOwned)
    {
        var realHits = hits.Where(h => !h.IsEmptyShell).ToList();
        var scoringHits = realHits.Count >= 5 ? realHits : hits;

        var genreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in scoringHits)
        {
            var weight = h.IsEmptyShell ? 0.3 : Math.Clamp(h.Score / 40.0, 0.5, 4.0);
            foreach (var g in TasteProfileHelpers.ExpandCanonicalGenres(h.Genres).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (TasteProfileHelpers.DefaultNoiseGenres.Contains(g))
                {
                    continue;
                }

                genreWeights[g] = genreWeights.GetValueOrDefault(g) + weight;
            }
        }

        profile.GenreWeights = genreWeights
            .OrderByDescending(kv => kv.Value)
            .Take(15)
            .ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 2), StringComparer.OrdinalIgnoreCase);

        if (scoringHits.Count > 0)
        {
            // Watch-unit weighted ratios (episodes vs movie engagement units) reflect true viewing volume
            // so 1-play synced movies do not drown out deeply binged anime/TV series.
            var totalWeight = 0.0;
            var animeWeight = 0.0;
            var seriesWeight = 0.0;
            foreach (var h in scoringHits)
            {
                var isSeries = string.Equals(h.MediaType, "tv", StringComparison.OrdinalIgnoreCase);
                double w;
                if (h.IsEmptyShell)
                {
                    w = 0.5;
                }
                else if (isSeries)
                {
                    var epUnits = Math.Max(4.0, h.PlayedEpisodes > 0 ? h.PlayedEpisodes : 6.0);
                    var rewatchMult = 1.0 + (0.25 * Math.Min(Math.Max(0, h.MaxPlayCount - 1), 3));
                    w = epUnits * rewatchMult;
                }
                else
                {
                    w = FaserF.Jellyfin.Common.Recommendations.ProportionalLibraryWeighter.MovieEngagementUnits
                        * Math.Clamp(h.MaxPlayCount, 1, 4);
                }

                totalWeight += w;
                if (h.IsAnime)
                {
                    animeWeight += w;
                }

                if (isSeries)
                {
                    seriesWeight += w;
                }
            }

            if (totalWeight > 0.0)
            {
                profile.AnimeAffinityRatio = Math.Round(animeWeight / totalWeight, 2);
                profile.SeriesAffinityRatio = Math.Round(seriesWeight / totalWeight, 2);
            }
        }

        var years = scoringHits.Where(h => h.Year.HasValue && h.Year.Value >= 1980).Select(h => h.Year!.Value).OrderBy(y => y).ToList();
        if (years.Count > 0)
        {
            profile.MedianPreferredYear = years[years.Count / 2];
        }

        profile.CompletedHits = hits
            .OrderByDescending(x => x.IsEmptyShell ? 0 : 1)
            .ThenByDescending(x => x.Score)
            .Select(x => x.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(80)
            .ToList();

        profile.InProgressTitles = inProgress
            .OrderByDescending(x => x.LastPlayed ?? DateTime.MinValue)
            .Select(x => x.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(25)
            .ToList();

        profile.RecentActivity = realHits
            .Where(h => h.LastPlayed.HasValue)
            .OrderByDescending(h => h.LastPlayed!.Value)
            .Select(h => h.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(15)
            .ToList();

        var seedPool = hits
            .Where(h => h.TmdbId.HasValue && !h.IsEmptyShell)
            .OrderByDescending(h => h.Score)
            .DistinctBy(h => (h.TmdbId!.Value, h.MediaType))
            .ToList();

        var chosenSeeds = new List<(int TmdbId, string MediaType, string Title)>();
        void TakeBucket(Func<EngagedEntry, bool> pred, int max)
        {
            var taken = 0;
            foreach (var e in seedPool.Where(pred))
            {
                if (chosenSeeds.Any(s => s.TmdbId == e.TmdbId!.Value && s.MediaType == e.MediaType))
                {
                    continue;
                }

                chosenSeeds.Add((e.TmdbId!.Value, e.MediaType, e.RawTitle));
                taken++;
                if (chosenSeeds.Count >= 16 || taken >= max)
                {
                    break;
                }
            }
        }

        TakeBucket(e => e.MediaType == "tv" && !e.IsAnime, 5);
        TakeBucket(e => e.MediaType == "tv" && e.IsAnime, 5);
        TakeBucket(e => e.MediaType == "movie" && e.IsAnime, 3);
        TakeBucket(e => e.MediaType == "movie" && !e.IsAnime, 3);
        TakeBucket(_ => true, 16);
        profile.SeedTmdbItems = chosenSeeds.Take(16).ToList();

        var hitGenreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in scoringHits)
        {
            foreach (var g in TasteProfileHelpers.ExpandCanonicalGenres(h.Genres).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!TasteProfileHelpers.DefaultNoiseGenres.Contains(g))
                {
                    hitGenreCounts[g] = hitGenreCounts.GetValueOrDefault(g) + 1;
                }
            }
        }

        var dropGenreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var droppedFranchises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in drops)
        {
            var fullKey = FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeTitleKey(d.RawTitle);
            if (!string.IsNullOrEmpty(fullKey))
            {
                droppedFranchises.Add(fullKey);
            }

            var baseKey = FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeFranchiseKey(d.RawTitle);
            if (!string.IsNullOrEmpty(baseKey) && baseKey.Length >= 4)
            {
                droppedFranchises.Add(baseKey);
            }

            foreach (var g in TasteProfileHelpers.ExpandCanonicalGenres(d.Genres).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!TasteProfileHelpers.DefaultNoiseGenres.Contains(g))
                {
                    dropGenreCounts[g] = dropGenreCounts.GetValueOrDefault(g) + 1;
                }
            }
        }

        profile.DroppedEarly = drops.Select(d => d.Label).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        profile.DroppedFranchiseKeys = droppedFranchises;
        profile.EarlyDropGenrePenalties = dropGenreCounts
            .ToDictionary(
                kv => kv.Key,
                kv =>
                {
                    var hitsForGenre = hitGenreCounts.GetValueOrDefault(kv.Key);
                    var raw = Math.Min(1.0, kv.Value * 0.35);
                    var dampened = raw * (kv.Value / (kv.Value + (hitsForGenre * 0.5)));
                    return Math.Round(dampened, 2);
                },
                StringComparer.OrdinalIgnoreCase)
            .Where(kv => kv.Value >= 0.05)
            .OrderByDescending(kv => kv.Value)
            .Take(15)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        profile.AllOwnedTitles = owned.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        profile.PriorityOwnedExclusions = priorityOwned
            .OrderByDescending(p => p.Priority)
            .Select(p => p.Title)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(160)
            .ToList();
    }

    private List<RecommendationLibraryInfo> GetUserLibraries(Jellyfin.Database.Implementations.Entities.User user, PluginConfiguration config)
    {
        var folders = _libraryManager.GetUserRootFolder().GetChildren(user, true);
        var includes = SplitCsv(config.RecommendationIncludedLibraries);
        var excludes = SplitCsv(config.RecommendationExcludedLibraries);

        var result = new List<RecommendationLibraryInfo>();
        foreach (var folder in folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(folder.Name))
            {
                continue;
            }

            var selected = includes.Count > 0
                ? includes.Any(inc => folder.Name.Contains(inc, StringComparison.OrdinalIgnoreCase))
                : !excludes.Any(exc => folder.Name.Contains(exc, StringComparison.OrdinalIgnoreCase));

            var collectionType = folder is CollectionFolder cf ? cf.CollectionType?.ToString() ?? string.Empty : string.Empty;
            result.Add(new RecommendationLibraryInfo
            {
                Id = folder.Id,
                Name = folder.Name,
                CollectionType = collectionType,
                SelectedByDefault = selected
            });
        }

        return result;
    }

    private static double ComputeRecencyBoost(DateTime? lastPlayed, DateTime nowUtc)
    {
        if (!lastPlayed.HasValue)
        {
            return 0.0;
        }

        var days = (nowUtc - lastPlayed.Value).TotalDays;
        return days switch
        {
            <= 7 => 20.0,
            <= 30 => 12.0,
            <= 90 => 5.0,
            _ => 0.0
        };
    }

    private static int? TryGetTmdbId(BaseItem item)
        => item.ProviderIds != null &&
           item.ProviderIds.TryGetValue("Tmdb", out var tmdbStr) &&
           int.TryParse(tmdbStr, out var parsedTmdb)
            ? parsedTmdb
            : null;

    private static List<RecommendationLibraryInfo> ResolveLibrarySelection(
        List<RecommendationLibraryInfo> availableLibraries,
        IReadOnlyCollection<Guid>? requestedIds,
        IReadOnlyCollection<string>? requestedNames,
        string? includedCsv,
        string? excludedCsv)
    {
        if (requestedIds != null && requestedIds.Count > 0)
        {
            var idSet = new HashSet<Guid>(requestedIds);
            return availableLibraries.Where(l => idSet.Contains(l.Id)).ToList();
        }

        if (requestedNames != null && requestedNames.Count > 0)
        {
            return availableLibraries
                .Where(l => requestedNames.Any(n => l.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var includes = SplitCsv(includedCsv);
        var excludes = SplitCsv(excludedCsv);
        if (includes.Count > 0)
        {
            return availableLibraries
                .Where(l => includes.Any(inc => l.Name.Contains(inc, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        return availableLibraries
            .Where(l => !excludes.Any(exc => l.Name.Contains(exc, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private static List<string> SplitCsv(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? new List<string>()
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
