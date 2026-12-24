using System;
using System.Collections.Generic;
using System.Linq;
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

        if (scope is "anime_movies" or "anime_series" or "anime_mix")
        {
            animePct = 100;
        }

        return (Math.Clamp(seriesPct, 0, 100), Math.Clamp(animePct, 0, 100));
    }

    /// <summary>
    /// Selects items using 2D series/movie x anime/live-action percentage quotas with franchise deduplication and graceful backfill.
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
        var targetSeries = (int)Math.Round(totalCount * (seriesPct / 100.0), MidpointRounding.AwayFromZero);
        var targetMovies = totalCount - targetSeries;
        var targetAnimeSeries = (int)Math.Round(targetSeries * (animePct / 100.0), MidpointRounding.AwayFromZero);
        var targetLiveSeries = targetSeries - targetAnimeSeries;
        var targetAnimeMovies = (int)Math.Round(targetMovies * (animePct / 100.0), MidpointRounding.AwayFromZero);
        var targetLiveMovies = targetMovies - targetAnimeMovies;

        var selected = new List<RecommendationItem>(totalCount);
        var pickedIndices = new HashSet<int>();
        var usedFranchises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool TryAdd(int idx)
        {
            if (pickedIndices.Contains(idx))
            {
                return false;
            }

            var item = candidates[idx];
            var franchiseKey = NormalizeTitleKey(StripFranchiseSuffix(item.Title));
            if (!string.IsNullOrEmpty(franchiseKey) && franchiseKey.Length >= 5 && !usedFranchises.Add(franchiseKey))
            {
                return false;
            }

            pickedIndices.Add(idx);
            selected.Add(item);
            return true;
        }

        var animeSeriesAdded = 0;
        var liveSeriesAdded = 0;
        var animeMoviesAdded = 0;
        var liveMoviesAdded = 0;

        // Pass 1: exact 2D bucket fill.
        for (var i = 0; i < candidates.Count && selected.Count < totalCount; i++)
        {
            var item = candidates[i];
            var isMovie = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
            if (!isMovie && item.IsAnime && animeSeriesAdded < targetAnimeSeries && TryAdd(i))
            {
                animeSeriesAdded++;
            }
            else if (!isMovie && !item.IsAnime && liveSeriesAdded < targetLiveSeries && TryAdd(i))
            {
                liveSeriesAdded++;
            }
            else if (isMovie && item.IsAnime && animeMoviesAdded < targetAnimeMovies && TryAdd(i))
            {
                animeMoviesAdded++;
            }
            else if (isMovie && !item.IsAnime && liveMoviesAdded < targetLiveMovies && TryAdd(i))
            {
                liveMoviesAdded++;
            }
        }

        // Pass 2: backfill within same media type first to preserve series/movie split.
        var seriesAdded = animeSeriesAdded + liveSeriesAdded;
        var moviesAdded = animeMoviesAdded + liveMoviesAdded;
        for (var i = 0; i < candidates.Count && selected.Count < totalCount; i++)
        {
            var isMovie = string.Equals(candidates[i].MediaType, "movie", StringComparison.OrdinalIgnoreCase);
            if (!isMovie && seriesAdded < targetSeries && TryAdd(i))
            {
                seriesAdded++;
            }
            else if (isMovie && moviesAdded < targetMovies && TryAdd(i))
            {
                moviesAdded++;
            }
        }

        // Pass 3: graceful backfill from any remaining non-duplicate candidate.
        for (var i = 0; i < candidates.Count && selected.Count < totalCount; i++)
        {
            TryAdd(i);
        }

        return selected;
    }
}
