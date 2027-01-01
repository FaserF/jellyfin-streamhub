using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class AiRecommendationService
{
    private static RecommendationTasteSummary BuildTasteSummary(UserTasteProfile profile)
        => new()
        {
            HitsAnalyzed = profile.CompletedHits.Count,
            InProgressCount = profile.InProgressTitles.Count,
            DropsAnalyzed = profile.DroppedEarly.Count,
            AnimeAffinityRatio = profile.AnimeAffinityRatio,
            SeriesAffinityRatio = profile.SeriesAffinityRatio,
            TopGenres = profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key).ToList(),
            MedianPreferredYear = profile.MedianPreferredYear,
            P25Year = profile.P25Year,
            P75Year = profile.P75Year,
            LibraryShares = new Dictionary<string, double>(profile.LibraryShares, StringComparer.OrdinalIgnoreCase),
            CatchUpCount = profile.CatchUpNewEpisodes.Count
        };

    private static HashSet<string> BuildExclusionSet(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        PluginConfiguration config,
        bool excludeInProgress = true,
        SyncExclusions? syncExclusions = null)
    {
        var excludedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var titleSources = profile.AllOwnedTitles.Concat(dismissed.Select(d => d.Title));
        if (excludeInProgress)
        {
            titleSources = titleSources.Concat(profile.InProgressTitles.Select(StripBracketSuffix));
        }

        foreach (var raw in titleSources)
        {
            AddExclusionKeys(excludedSet, raw);
        }

        foreach (var key in profile.OwnedTitleKeys.Concat(profile.RatedExclusionKeys))
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                excludedSet.Add(key);
            }
        }

        if (!string.IsNullOrWhiteSpace(config.ConsumetSubscribedShows))
        {
            foreach (var slug in config.ConsumetSubscribedShows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var readable = Regex.Replace(slug, @"-\d+$", string.Empty).Replace('-', ' ').Trim();
                AddExclusionKeys(excludedSet, readable);
            }
        }

        if (config.RecommendationExcludeSyncExclusions && syncExclusions != null)
        {
            excludedSet.UnionWith(syncExclusions.TitleKeys);
        }

        if (config.RecommendationExcludeSyncExclusions && !string.IsNullOrWhiteSpace(config.ConsumetExcludedShows))
        {
            foreach (var excludedToken in Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows))
            {
                var readable = Regex.Replace(excludedToken, @"-(?=[0-9a-f]*\d)[0-9a-f]{5}(?:-\d+)?$|-\d+$", string.Empty, RegexOptions.IgnoreCase)
                    .Replace('-', ' ')
                    .Trim();
                AddExclusionKeys(excludedSet, readable);
            }
        }

        return excludedSet;
    }

    private static List<Guid> ResolveTargetUsers(List<RecommendationUserInfo> allUsers, PluginConfiguration config)
    {
        var raw = config.AutoRecommendTargetUserIds?.Trim();
        if (string.Equals(raw, "*", StringComparison.Ordinal))
        {
            return allUsers.Select(u => u.Id).ToList();
        }

        if (!string.IsNullOrWhiteSpace(raw))
        {
            var parsed = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .Distinct()
                .ToList();
            if (parsed.Count > 0)
            {
                return parsed;
            }
        }

        if (Guid.TryParse(config.AutoRecommendTargetUserId, out var singleId) && singleId != Guid.Empty)
        {
            return new List<Guid> { singleId };
        }

        return new List<Guid> { allUsers[0].Id };
    }

    /// <summary>
    /// Computes a composite taste score for an unwatched local item using <see cref="TasteScorer"/> from <c>FaserF.Jellyfin.Common</c>.
    /// </summary>
    public static double ScoreLocalCandidate(
        LocalMediaCandidate candidate,
        UserTasteProfile profile,
        int minEpisodes,
        bool enableEarlyDropPenalty = true,
        UserRecommendationPreferences? userPrefs = null)
    {
        var hasMetadata = candidate.Genres.Count > 0 && !string.IsNullOrWhiteSpace(candidate.Overview);
        var isUnverifiedHighRating = candidate.VoteCount == 0 && candidate.CommunityRating is >= 9.6;
        var effectiveVotes = isUnverifiedHighRating ? 15 : (hasMetadata && candidate.TmdbId.HasValue ? 200 : (candidate.Genres.Count > 0 ? 40 : 0));
        var normType = string.Equals(candidate.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
        var specCandidate = new RecommendationCandidate
        {
            Title = candidate.Title,
            MediaType = normType,
            Rating = candidate.CommunityRating,
            VoteCount = effectiveVotes,
            Genres = candidate.Genres,
            Tags = candidate.Tags,
            OriginalLanguage = candidate.OriginalLanguage,
            HasOverview = !string.IsNullOrWhiteSpace(candidate.Overview),
            TmdbId = candidate.TmdbId,
            IsLocalLibrary = candidate.IsLocalLibrary,
            IsAnime = candidate.IsAnime,
            EpisodeCount = candidate.EpisodeCount,
            EpisodeRuntimeMin = candidate.EpisodeRuntimeMin,
            Year = candidate.Year,
            LibraryId = candidate.LibraryId,
            LibraryName = candidate.LibraryName
        };

        var cfg = new RecommendationProfileConfig
        {
            MinEpisodes = Math.Max(1, minEpisodes),
            EarlyDropPenalty = enableEarlyDropPenalty
        };

        var baseScore = TasteScorer.Score(specCandidate, profile.ToTasteSummary(), cfg).Score;
        return baseScore + RecommendationScoreAdjuster.ComputeTotalAdjustment(
            candidate.Title, normType, candidate.Year, candidate.EpisodeCount, candidate.VoteCount, profile, userPrefs);
    }

    private static List<LocalMediaCandidate> BuildBalancedLocalPool(
        List<LocalMediaCandidate> ranked,
        bool hasExplicitQuotas,
        int targetMovies,
        int targetSeries,
        int maxPool,
        int seriesPct = 70,
        int animePct = 50)
    {
        if (maxPool <= 0 || ranked.Count == 0)
        {
            return new List<LocalMediaCandidate>();
        }

        var movieQuota = hasExplicitQuotas
            ? (targetMovies > 0 ? Math.Max(10, (int)Math.Round(maxPool * ((double)targetMovies / Math.Max(1, targetMovies + targetSeries)))) : 0)
            : (seriesPct >= 100 ? 0 : Math.Clamp((int)Math.Round(maxPool * ((100 - seriesPct) / 100.0)), 10, Math.Max(10, maxPool - 10)));
        var seriesQuota = hasExplicitQuotas
            ? (targetSeries > 0 ? Math.Max(0, maxPool - movieQuota) : 0)
            : Math.Max(0, maxPool - movieQuota);

        var moviesAll = ranked.Where(c => string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase)).ToList();
        var seriesAll = ranked.Where(c => !string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase)).ToList();
        var liveMovies = moviesAll.Where(c => !c.IsAnime).ToList();
        var animeMovies = moviesAll.Where(c => c.IsAnime).ToList();
        var liveSeries = seriesAll.Where(c => !c.IsAnime).ToList();
        var animeSeries = seriesAll.Where(c => c.IsAnime).ToList();

        var pool = new List<LocalMediaCandidate>(maxPool);
        var usedIds = new HashSet<Guid>();
        void AddFrom(IEnumerable<LocalMediaCandidate> source, int take)
        {
            if (take <= 0)
            {
                return;
            }

            var added = 0;
            foreach (var item in source)
            {
                if (added >= take || pool.Count >= maxPool)
                {
                    break;
                }

                if (item.ItemId == Guid.Empty || usedIds.Add(item.ItemId))
                {
                    pool.Add(item);
                    added++;
                }
            }
        }

        if (movieQuota > 0)
        {
            var animeMovieTake = animePct >= 100 ? movieQuota : (animePct <= 0 ? 0 : Math.Max(0, movieQuota - (int)Math.Ceiling(movieQuota * 0.65)));
            var liveMovieTake = movieQuota - animeMovieTake;
            AddFrom(liveMovies, liveMovieTake);
            AddFrom(animeMovies, animeMovieTake);
            AddFrom(moviesAll, movieQuota - pool.Count);
        }

        if (seriesQuota > 0)
        {
            var liveFloor = animePct < 100 ? Math.Min(12, seriesQuota / 3) : 0;
            var animeSeriesTake = animePct >= 100 ? seriesQuota : (animePct <= 0 ? 0 : Math.Clamp((int)Math.Round(seriesQuota * (animePct / 100.0)), Math.Min(6, seriesQuota), Math.Max(0, seriesQuota - liveFloor)));
            var liveSeriesTake = seriesQuota - animeSeriesTake;
            AddFrom(animeSeries, animeSeriesTake);
            AddFrom(liveSeries, liveSeriesTake);
            AddFrom(seriesAll, seriesQuota - (pool.Count - Math.Min(movieQuota, pool.Count)));
        }

        if (pool.Count < maxPool)
        {
            AddFrom(ranked, maxPool - pool.Count);
        }

        return pool;
    }

    private static RecommendationItem MapLocalCandidate(LocalMediaCandidate c, string reason, string metadataSource)
        => new()
        {
            ItemId = c.ItemId != Guid.Empty ? c.ItemId : null,
            Title = c.Title,
            Year = c.Year,
            MediaType = c.MediaType == "movie" ? "movie" : "series",
            EpisodeCount = c.EpisodeCount,
            RuntimeMinutes = c.EpisodeRuntimeMin,
            EpisodeRuntimeMinutes = c.MediaType == "movie" ? null : c.EpisodeRuntimeMin,
            PosterUrl = c.ItemId != Guid.Empty ? $"/Items/{c.ItemId:N}/Images/Primary?maxWidth=300&quality=90" : null,
            Genres = c.Genres,
            Rating = c.CommunityRating,
            VoteCount = c.VoteCount > 0 ? c.VoteCount : null,
            OriginalLanguage = c.OriginalLanguage,
            Reason = reason,
            TmdbId = c.TmdbId,
            IsAnime = c.IsAnime,
            LibraryName = c.LibraryName,
            IsLocalLibrary = c.IsLocalLibrary,
            ResolvableViaStreamHub = true,
            MetadataSource = metadataSource,
            Slug = SeerrBridgeService.ToSlug(c.Title)
        };

    private static List<RecommendationItem> SelectWithQuotas(
        List<RecommendationItem> candidates,
        RecommendationRequest request,
        int targetMovies,
        int targetSeries,
        int totalCount,
        UserTasteProfile? profile = null,
        PluginConfiguration? config = null)
    {
        if (!request.MovieCount.HasValue && !request.SeriesCount.HasValue)
        {
            return profile != null && config != null
                ? SelectWithRatios(candidates, request, profile, config, totalCount)
                : candidates.Take(totalCount).ToList();
        }

        var selected = new List<RecommendationItem>();
        var usedFranchises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moviesAdded = 0;
        var seriesAdded = 0;
        foreach (var item in candidates)
        {
            if (selected.Count >= totalCount)
            {
                break;
            }

            var isMovie = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
            if ((isMovie && moviesAdded >= targetMovies) || (!isMovie && seriesAdded >= targetSeries))
            {
                continue;
            }

            var franchiseKey = NormalizeTitleKey(StripFranchiseSuffix(item.Title));
            if (!string.IsNullOrEmpty(franchiseKey) && franchiseKey.Length >= 5 && !usedFranchises.Add(franchiseKey))
            {
                continue;
            }

            selected.Add(item);
            if (isMovie)
            {
                moviesAdded++;
            }
            else
            {
                seriesAdded++;
            }
        }

        return selected;
    }

    internal static List<string> MapTmdbGenreIds(IReadOnlyList<int>? genreIds)
        => TasteProfileHelpers.MapTmdbGenreIds(genreIds);

    public static string NormalizeTitleKey(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var clean = TasteProfileHelpers.CleanDisplayTitle(title);
        var noYear = Regex.Replace(clean, @"\(\d{4}\)", string.Empty);
        var alnum = Regex.Replace(noYear.ToLowerInvariant(), @"[^a-z0-9]+", " ");
        return alnum.Trim();
    }

    private static string StripBracketSuffix(string title)
        => Regex.Replace(title, @"\s*\[[^\]]+\]\s*$", string.Empty).Trim();

    private static void AddExclusionKeys(HashSet<string> excludedSet, string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return;
        }

        var fullKey = NormalizeTitleKey(rawTitle);
        if (!string.IsNullOrEmpty(fullKey))
        {
            excludedSet.Add(fullKey);
        }

        var stripped = StripFranchiseSuffix(rawTitle);
        var baseKey = NormalizeTitleKey(stripped);
        if (!string.IsNullOrEmpty(baseKey) && baseKey != fullKey && baseKey.Length >= 5)
        {
            excludedSet.Add(baseKey);
        }
    }

    internal static string StripFranchiseSuffix(string title)
    {
        var cleaned = Regex.Replace(StripBracketSuffix(title), @"\s*\(\d{4}\)\s*$", string.Empty).Trim();
        var colonIdx = cleaned.IndexOf(':');
        if (colonIdx > 3)
        {
            cleaned = cleaned[..colonIdx].Trim();
        }

        var dashSubIdx = cleaned.IndexOf(" -", StringComparison.Ordinal);
        if (dashSubIdx > 4)
        {
            cleaned = cleaned[..dashSubIdx].Trim();
        }

        return Regex.Replace(
            cleaned,
            @"\s+(Kai|One Pace|Season\s*\d+|Part\s*\d+|Movie\s*\d*|0)$",
            string.Empty,
            RegexOptions.IgnoreCase).Trim();
    }

    internal static bool IsTitleExcluded(string title, HashSet<string> excludedNormalized)
    {
        var key = NormalizeTitleKey(title);
        if (string.IsNullOrEmpty(key) || excludedNormalized.Contains(key))
        {
            return true;
        }

        var baseKey = NormalizeTitleKey(StripFranchiseSuffix(title));
        return !string.IsNullOrEmpty(baseKey) && baseKey != key && baseKey.Length >= 5 && excludedNormalized.Contains(baseKey);
    }

    internal static bool IsExcludedByTitleOrFranchise(
        string title,
        HashSet<string> excludedNormalized,
        IReadOnlyCollection<string>? franchisePatterns)
        => IsTitleExcluded(title, excludedNormalized) || FranchiseMatcher.IsFranchiseExcluded(title, franchisePatterns);

    private static string TruncatePreview(string? value, int maxLen)
        => string.IsNullOrEmpty(value) ? "(empty)" : (value.Length <= maxLen ? value : value[..maxLen] + "...");

    private async Task EnrichItemAsync(RecommendationItem item, string mediaScope, PluginConfiguration config, CancellationToken cancellationToken)
    {
        try
        {
            var isAnimeScope = mediaScope is "anime_series" or "anime_movies" or "anime_mix" ||
                               item.Genres.Any(g => g.Contains("anime", StringComparison.OrdinalIgnoreCase));
            var expectedMediaType = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
            var matches = isAnimeScope
                ? await _seerrBridge.DiscoverAnimeAsync(item.Title, config, cancellationToken).ConfigureAwait(false)
                : await _seerrBridge.SearchMediaAsync(item.Title, expectedMediaType, config, cancellationToken).ConfigureAwait(false);
            if (matches.Count == 0 && !isAnimeScope)
            {
                matches = await _seerrBridge.DiscoverAnimeAsync(item.Title, config, cancellationToken).ConfigureAwait(false);
            }

            var targetKey = NormalizeTitleKey(item.Title);
            var best = matches
                .Where(m => string.IsNullOrWhiteSpace(expectedMediaType) || string.Equals(m.MediaType, expectedMediaType, StringComparison.OrdinalIgnoreCase) || matches.All(x => !string.Equals(x.MediaType, expectedMediaType, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(m => string.Equals(NormalizeTitleKey(m.Title), targetKey, StringComparison.OrdinalIgnoreCase) ? 10 : 0)
                .ThenBy(m => item.Year.HasValue && m.Year.HasValue ? Math.Abs(m.Year.Value - item.Year.Value) : 5)
                .ThenByDescending(m => m.VoteCount ?? 0)
                .FirstOrDefault();

            if (best == null)
            {
                return;
            }

            item.PosterUrl = best.PosterUrl;
            item.Rating = best.Rating;
            item.VoteCount = best.VoteCount;
            item.OriginalLanguage = best.OriginalLanguage;
            if (best.GenreIds != null && best.GenreIds.Count > 0)
            {
                foreach (var g in MapTmdbGenreIds(best.GenreIds))
                {
                    if (!item.Genres.Contains(g, StringComparer.OrdinalIgnoreCase))
                    {
                        item.Genres.Add(g);
                    }
                }
            }

            item.IsAnime = TasteProfileHelpers.IsLikelyAnime(item.Genres, best.OriginalLanguage, null, best.Source);
            item.MetadataSource = best.Source;
            if (string.Equals(best.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(best.Id, out var resolvedTmdbId) && resolvedTmdbId > 0)
            {
                var details = await _seerrBridge.FetchMediaDetailsAsync(resolvedTmdbId, best.MediaType, config, cancellationToken).ConfigureAwait(false);
                if (details != null)
                {
                    item.RuntimeMinutes = details.RuntimeMinutes ?? item.RuntimeMinutes;
                    item.EpisodeRuntimeMinutes = item.MediaType == "movie" ? null : (details.RuntimeMinutes ?? item.EpisodeRuntimeMinutes);
                    item.EpisodeCount = details.NumberOfEpisodes ?? item.EpisodeCount;
                    item.Rating = details.Rating ?? item.Rating;
                    item.VoteCount = details.VoteCount ?? item.VoteCount;
                    item.OriginalLanguage = details.OriginalLanguage ?? item.OriginalLanguage;
                    item.PosterUrl = details.PosterUrl ?? item.PosterUrl;
                    item.StreamingProviders = details.StreamingProviders.ToList();
                }
            }
            if (!item.Year.HasValue && best.Year.HasValue)
            {
                item.Year = best.Year;
            }

            if (string.Equals(best.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(best.Id, out var tmdbId))
            {
                item.TmdbId = tmdbId;
            }

            if (!string.IsNullOrWhiteSpace(best.Slug))
            {
                item.Slug = best.Slug;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Metadata enrichment failed for recommendation {Title}", item.Title);
        }
    }
}
