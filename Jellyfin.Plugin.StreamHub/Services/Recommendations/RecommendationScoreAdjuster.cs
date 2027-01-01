using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Pure scoring and diversity adjustments layered on top of <see cref="TasteScorer"/>:
/// opt-in &gt;13-episode soft boost, progressive era decay, future unverified guard,
/// unwatched sequel-movie penalty, and anime/live-action interleaving.
/// </summary>
public static class RecommendationScoreAdjuster
{
    public const double LongSeriesSoftBoost = 10.0;
    public const double FutureUnverifiedPenalty = -10.0;
    public const double MaxEraDistancePenalty = 18.0;
    public const double UnwatchedSequelPenalty = -12.0;

    private static readonly Regex SequelMovieRegex = new(
        @"\b(?:Part\s*(?:[2-9]|Two|Three|Four|Five|II|III|IV|V)|Chapter\s*(?:[2-9]|Two|Three|Four|II|III|IV)|Movie\s*(?:[2-9]|II|III)|Vol\.?\s*(?:[2-9]|II|III|IV))\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TrailingSequelNumberRegex = new(
        @"^(?<base>\S.{2,}?)\s+(?:[2-5]|II|III|IV)(?:\s*[:\-–—].*|\s*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Returns a moderate soft boost (+10.0 pts) when a user opted in to preferring longer series
    /// and the candidate series has strictly more episodes than the configured threshold.
    /// Shorter series receive 0.0 (never excluded).
    /// </summary>
    public static double ComputeLongSeriesPreferenceBoost(
        string mediaType,
        int? episodeCount,
        UserRecommendationPreferences? prefs)
    {
        if (prefs == null || !prefs.PreferLongerSeries)
        {
            return 0.0;
        }

        if (string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
        {
            return 0.0;
        }

        if (!episodeCount.HasValue || episodeCount.Value <= 0)
        {
            return 0.0;
        }

        var threshold = Math.Max(1, prefs.PreferredMinEpisodes);
        return episodeCount.Value > threshold ? LongSeriesSoftBoost : 0.0;
    }

    /// <summary>
    /// Penalizes titles released well before the user's preferred era floor (progressive -1 pt/yr capped at -18)
    /// and unverified future releases with fewer than 50 votes (-10 pts).
    /// </summary>
    public static double ComputeEraDistancePenalty(
        int? year,
        int voteCount,
        UserTasteProfile profile,
        int? currentYearUtc = null)
    {
        if (!year.HasValue || year.Value <= 0)
        {
            return 0.0;
        }

        var nowYear = currentYearUtc ?? DateTime.UtcNow.Year;
        if (year.Value > nowYear && voteCount < 50)
        {
            return FutureUnverifiedPenalty;
        }

        if (!profile.P25Year.HasValue && !profile.MedianPreferredYear.HasValue)
        {
            return 0.0;
        }

        var anchor = profile.P25Year ?? (profile.MedianPreferredYear!.Value - 5.0);
        var softFloor = Math.Max(1995, (int)Math.Floor(anchor) - 5);
        if (year.Value < softFloor)
        {
            return -Math.Min(MaxEraDistancePenalty, (softFloor - year.Value) * 1.0);
        }

        return 0.0;
    }

    /// <summary>
    /// Penalizes sequel movies (Part/Chapter/Movie/Vol 2+ or bare trailing 2-5/II-IV)
    /// when the parent franchise is not in the user's owned library.
    /// </summary>
    public static double ComputeUnwatchedSequelPenalty(
        string title,
        string mediaType,
        UserTasteProfile profile)
    {
        if (string.IsNullOrWhiteSpace(title) || !string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
        {
            return 0.0;
        }

        var seqMatch = SequelMovieRegex.Match(title);
        var trailingMatch = TrailingSequelNumberRegex.Match(title);
        if (!seqMatch.Success && !trailingMatch.Success)
        {
            return 0.0;
        }

        var franchiseKey = RecommendationGenreHelpers.NormalizeFranchiseKey(title);
        if (!string.IsNullOrEmpty(franchiseKey) && profile.OwnedFranchiseKeys.Contains(franchiseKey))
        {
            return 0.0;
        }

        if (trailingMatch.Success)
        {
            var baseKey = RecommendationGenreHelpers.NormalizeFranchiseKey(trailingMatch.Groups["base"].Value);
            if (!string.IsNullOrEmpty(baseKey) && profile.OwnedFranchiseKeys.Contains(baseKey))
            {
                return 0.0;
            }
        }

        return UnwatchedSequelPenalty;
    }

    /// <summary>
    /// Applies a soft rating quality adjustment for movies: penalizes sub-7.2 titles
    /// and rewards well-voted 7.5+ movies so single-seed mediocre movies don't crowd out top picks.
    /// </summary>
    public static double ComputeMovieRatingQualityAdjustment(
        string mediaType,
        double? rating,
        int voteCount)
    {
        if (!string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) || !rating.HasValue)
        {
            return 0.0;
        }

        if (rating.Value < 7.2)
        {
            return -Math.Min(8.0, (7.2 - rating.Value) * 10.0);
        }

        if (rating.Value >= 7.5 && voteCount >= 200)
        {
            return Math.Min(6.0, (rating.Value - 7.3) * 6.0);
        }

        return 0.0;
    }

    /// <summary>
    /// Computes the balanced Seerr seed boost scaling with the number of distinct matched seeds.
    /// </summary>
    public static double ComputeSeedBoost(bool fromSeedRecommendation, int matchedSeedCount)
    {
        if (matchedSeedCount <= 0 && !fromSeedRecommendation)
        {
            return 0.0;
        }

        var extraSeeds = Math.Max(0, matchedSeedCount - 1);
        return fromSeedRecommendation
            ? 8.0 + Math.Min(6.0, extraSeeds * 3.0)
            : 5.0 + Math.Min(4.0, extraSeeds * 2.0);
    }

    /// <summary>
    /// Sums all pure scoring adjustments for a candidate.
    /// </summary>
    public static double ComputeTotalAdjustment(
        string title,
        string mediaType,
        int? year,
        int? episodeCount,
        int voteCount,
        UserTasteProfile profile,
        UserRecommendationPreferences? prefs,
        int? currentYearUtc = null,
        double? rating = null)
        => ComputeLongSeriesPreferenceBoost(mediaType, episodeCount, prefs)
           + ComputeEraDistancePenalty(year, voteCount, profile, currentYearUtc)
           + ComputeUnwatchedSequelPenalty(title, mediaType, profile)
           + ComputeMovieRatingQualityAdjustment(mediaType, rating, voteCount);

    /// <summary>
    /// Proportionally interleaves anime and live-action picks using relative order within each bucket
    /// so top slots reflect <paramref name="animePct"/> instead of clustering all anime first.
    /// </summary>
    public static List<RecommendationItem> InterleaveAnimeAndLiveAction(
        IReadOnlyList<RecommendationItem> items,
        int animePct)
    {
        if (items.Count <= 2)
        {
            return new List<RecommendationItem>(items);
        }

        var anime = new Queue<RecommendationItem>();
        var live = new Queue<RecommendationItem>();
        foreach (var item in items)
        {
            if (item.IsAnime)
            {
                anime.Enqueue(item);
            }
            else
            {
                live.Enqueue(item);
            }
        }

        if (anime.Count == 0 || live.Count == 0)
        {
            return new List<RecommendationItem>(items);
        }

        var targetRatio = Math.Clamp(animePct, 5, 95) / 100.0;
        var result = new List<RecommendationItem>(items.Count);
        var animePlaced = 0;

        while (anime.Count > 0 || live.Count > 0)
        {
            if (anime.Count == 0)
            {
                result.Add(live.Dequeue());
                continue;
            }

            if (live.Count == 0)
            {
                result.Add(anime.Dequeue());
                continue;
            }

            var nextTotal = result.Count + 1;
            var errPlaceAnime = Math.Abs(((double)(animePlaced + 1) / nextTotal) - targetRatio);
            var errPlaceLive = Math.Abs(((double)animePlaced / nextTotal) - targetRatio);
            if (errPlaceAnime < errPlaceLive || (Math.Abs(errPlaceAnime - errPlaceLive) < 1e-9 && targetRatio >= 0.5))
            {
                result.Add(anime.Dequeue());
                animePlaced++;
            }
            else
            {
                result.Add(live.Dequeue());
            }
        }

        return result;
    }
}
