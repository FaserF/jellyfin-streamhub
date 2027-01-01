using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class AiRecommendationService
{
    /// <summary>
    /// Computes the negative score penalty from early-dropped franchises and genres when enabled.
    /// </summary>
    public static double ComputeEarlyDropPenalty(
        string title,
        IReadOnlyCollection<string>? genres,
        UserTasteProfile profile,
        bool enableEarlyDropPenalty)
    {
        if (!enableEarlyDropPenalty || profile == null)
        {
            return 0.0;
        }

        var penalty = 0.0;
        if (profile.DroppedFranchiseKeys.Count > 0 && !string.IsNullOrWhiteSpace(title))
        {
            var fullKey = NormalizeTitleKey(title);
            var baseKey = NormalizeTitleKey(StripFranchiseSuffix(title));
            if ((!string.IsNullOrEmpty(fullKey) && profile.DroppedFranchiseKeys.Contains(fullKey)) ||
                (!string.IsNullOrEmpty(baseKey) && baseKey.Length >= 5 && profile.DroppedFranchiseKeys.Contains(baseKey)))
            {
                penalty += 35.0;
            }
        }

        if (profile.EarlyDropGenrePenalties.Count > 0 && genres != null && genres.Count > 0)
        {
            var genreSum = 0.0;
            foreach (var g in TasteProfileHelpers.ExpandCanonicalGenres(genres).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (profile.EarlyDropGenrePenalties.TryGetValue(g, out var p) && p > 0)
                {
                    genreSum += p;
                }
            }

            if (genreSum > 0)
            {
                penalty += Math.Min(1.5, genreSum) * 12.0;
            }
        }

        return -penalty;
    }

    /// <summary>
    /// Resolves effective series and anime target percentages (0-100) from request overrides, config, and taste profile (-1 = Auto).
    /// </summary>
    public static (int SeriesPct, int AnimePct) ResolveEffectiveRatios(
        RecommendationRequest request,
        UserTasteProfile profile,
        PluginConfiguration config)
    {
        var rawSeries = request.SeriesRatioPct ?? config.RecommendationSeriesRatioPct;
        var seriesPct = rawSeries < 0
            ? (double.IsFinite(profile.SeriesAffinityRatio) ? (int)Math.Round(Math.Clamp(profile.SeriesAffinityRatio, 0.0, 1.0) * 100.0) : 50)
            : rawSeries;

        var rawAnime = request.AnimeRatioPct ?? config.RecommendationAnimeRatioPct;
        var animePct = rawAnime < 0
            ? (double.IsFinite(profile.AnimeAffinityRatio) ? (int)Math.Round(Math.Clamp(profile.AnimeAffinityRatio, 0.0, 1.0) * 100.0) : 50)
            : rawAnime;

        var scope = (request.MediaType ?? string.Empty).Trim().ToLowerInvariant();
        if (scope is "movies" or "anime_movies")
        {
            seriesPct = 0;
        }
        else if (scope is "series" or "anime_series")
        {
            seriesPct = 100;
        }
        else if (rawSeries < 0 && profile.SeriesAffinityRatio is > 0.02 and < 0.98)
        {
            seriesPct = Math.Clamp(seriesPct, 25, 80);
        }

        if (scope is "anime_movies" or "anime_series" or "anime_mix")
        {
            animePct = 100;
        }
        else if (rawAnime < 0)
        {
            animePct = !double.IsFinite(profile.AnimeAffinityRatio) || profile.AnimeAffinityRatio < 0.02
                ? 0
                : Math.Clamp((int)Math.Round(profile.AnimeAffinityRatio * 100.0), 0, 100);
        }

        return (Math.Clamp(seriesPct, 0, 100), Math.Clamp(animePct, 0, 100));
    }

    /// <summary>
    /// Selects items using 2D series/movie x anime/live-action percentage quotas via <see cref="RatioQuotaSelector"/>
    /// from <c>FaserF.Jellyfin.Common</c> with franchise deduplication and deterministic backfill.
    /// </summary>
    public static List<RecommendationItem> SelectWithRatios(
        List<RecommendationItem> candidates,
        RecommendationRequest request,
        UserTasteProfile profile,
        PluginConfiguration config,
        int totalCount)
    {
        if (totalCount <= 0 || candidates.Count == 0)
        {
            return new List<RecommendationItem>();
        }

        var (seriesPct, animePct) = ResolveEffectiveRatios(request, profile, config);
        if (animePct == 0)
        {
            candidates = candidates.Where(c => !c.IsAnime).ToList();
            if (candidates.Count == 0)
            {
                return new List<RecommendationItem>();
            }
        }
        var byIndex = new List<(RecommendationItem Item, RankedRecommendation Ranked)>(candidates.Count);
        var rankedToItem = new Dictionary<RecommendationCandidate, RecommendationItem>(ReferenceEqualityComparer.Instance);

        for (var i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            var mediaType = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
            var cand = new RecommendationCandidate
            {
                Title = item.Title,
                MediaType = mediaType,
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

            // Preserve caller's upstream order using descending positional score tie-broken by Bayesian rating.
            var posScore = (candidates.Count - i) * 100.0;
            var bayesian = TasteScorer.ComputeBayesianRating(item.Rating, item.VoteCount ?? 0);
            var normalizedGenres = RecommendationGenreHelpers.NormalizeGenres(item.Genres);
            var franchiseKey = RecommendationGenreHelpers.NormalizeFranchiseKey(item.Title);
            var ranked = new RankedRecommendation(cand, posScore, bayesian, normalizedGenres, franchiseKey);
            byIndex.Add((item, ranked));
            rankedToItem[cand] = item;
        }

        var selected = RatioQuotaSelector.Select(
            byIndex.Select(x => x.Ranked),
            totalCount,
            seriesPct,
            animePct,
            profile.ToTasteSummary());

        var mapped = selected
            .Select(r => rankedToItem[r.Candidate])
            .ToList();
        return RecommendationScoreAdjuster.InterleaveAnimeAndLiveAction(mapped, animePct);
    }
}
