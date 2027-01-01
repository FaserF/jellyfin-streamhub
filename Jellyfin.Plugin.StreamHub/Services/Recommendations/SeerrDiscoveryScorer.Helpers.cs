using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public sealed partial class SeerrDiscoveryScorer
{
    private static readonly Dictionary<string, int> CanonicalGenreToTmdbMovieId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Action"] = 28, ["Adventure"] = 12, ["Animation"] = 16, ["Comedy"] = 35,
        ["Crime"] = 80, ["Drama"] = 18, ["Family"] = 10751, ["Fantasy"] = 14,
        ["History"] = 36, ["Horror"] = 27, ["Music"] = 10402, ["Mystery"] = 9648,
        ["Romance"] = 10749, ["Science Fiction"] = 878, ["Thriller"] = 53, ["War"] = 10752, ["Western"] = 37
    };

    private static readonly Dictionary<string, int> CanonicalGenreToTmdbTvId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Action"] = 10759, ["Adventure"] = 10759, ["Animation"] = 16, ["Comedy"] = 35,
        ["Crime"] = 80, ["Drama"] = 18, ["Family"] = 10751, ["Fantasy"] = 10765,
        ["Mystery"] = 9648, ["Science Fiction"] = 10765, ["War"] = 10768, ["Western"] = 37
    };

    internal static RecommendationProfileConfig BuildProfileConfig(PluginConfiguration config, bool enableEarlyDropPenalty)
    {
        var subscribed = string.IsNullOrWhiteSpace(config.RecommendationSubscribedStreamingProviders)
            ? Array.Empty<string>()
            : config.RecommendationSubscribedStreamingProviders.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var excludedLangs = string.IsNullOrWhiteSpace(config.RecommendationExcludedLanguages)
            ? Array.Empty<string>()
            : config.RecommendationExcludedLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var excludedTags = string.IsNullOrWhiteSpace(config.RecommendationExcludedTags)
            ? Array.Empty<string>()
            : config.RecommendationExcludedTags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new RecommendationProfileConfig
        {
            SeriesRatioPct = config.RecommendationSeriesRatioPct,
            AnimeRatioPct = config.RecommendationAnimeRatioPct,
            ExcludeInProgress = config.RecommendationExcludeInProgress,
            EarlyDropPenalty = enableEarlyDropPenalty,
            MinRating = config.RecommendationMinRating,
            MinEpisodes = config.RecommendationDefaultMinEpisodes,
            MinYear = config.RecommendationMinYear,
            MaxYear = config.RecommendationMaxYear,
            ExcludedTags = excludedTags,
            ExcludedLanguages = excludedLangs,
            SubscribedStreamingProviders = subscribed,
            ExcludeSubscribedProviders = string.Equals(config.RecommendationStreamingProviderPolicy, "exclude", StringComparison.OrdinalIgnoreCase)
        };
    }

    internal static bool HasSubscribedProvider(IReadOnlyList<string> itemProviders, IReadOnlyList<string> subscribed)
        => itemProviders.Count > 0 && subscribed.Count > 0 &&
           itemProviders.Any(p => subscribed.Any(s => p.Contains(s, StringComparison.OrdinalIgnoreCase) || s.Contains(p, StringComparison.OrdinalIgnoreCase)));

    internal static List<ScoredDiscoveryCandidate> SelectBalancedForEnrichment(List<ScoredDiscoveryCandidate> pool, int maxTotal, bool allowAnime = true)
    {
        if (pool.Count <= maxTotal)
        {
            return pool.OrderByDescending(c => c.Score).ToList();
        }

        var sorted = pool.OrderByDescending(c => c.Score).ToList();
        var selected = new List<ScoredDiscoveryCandidate>(maxTotal);
        var seen = new HashSet<ScoredDiscoveryCandidate>();

        void Take(Func<ScoredDiscoveryCandidate, bool> pred, int quota)
        {
            foreach (var c in sorted.Where(pred))
            {
                if (selected.Count >= maxTotal || quota <= 0) break;
                if (seen.Add(c))
                {
                    selected.Add(c);
                    quota--;
                }
            }
        }

        Take(c => string.Equals(c.Item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) && !c.IsAnime, allowAnime ? 18 : 27);
        Take(c => !string.Equals(c.Item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) && !c.IsAnime, allowAnime ? 18 : 27);
        if (allowAnime)
        {
            Take(c => c.IsAnime, 18);
        }

        Take(_ => true, maxTotal);
        return selected;
    }

    internal static void AssignMatchPercents(IReadOnlyList<ScoredDiscoveryCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return;
        }

        var min = candidates.Min(c => c.Score);
        var max = candidates.Max(c => c.Score);
        var span = max - min;
        foreach (var c in candidates)
        {
            c.MatchPercent = span > 0.001
                ? (int)Math.Round(Math.Clamp(62.0 + (((c.Score - min) / span) * 35.0), 50.0, 99.0))
                : 82;
        }
    }

    public static List<RecommendationItem> SelectFallbackItems(
        IReadOnlyList<ScoredDiscoveryCandidate> candidates,
        HashSet<string> excludedSet,
        HashSet<string>? alreadySelected,
        RecommendationRequest request,
        PluginConfiguration config,
        int targetMovies,
        int targetSeries,
        int totalCount,
        UserTasteProfile? profile = null)
    {
        var items = new List<RecommendationItem>();
        var minRating = request.MinRating ?? config.RecommendationMinRating;
        var minVotes = request.MinVoteCount ?? config.RecommendationMinVoteCount;

        foreach (var scored in candidates.OrderByDescending(c => c.Score))
        {
            var c = scored.Item;
            if (string.IsNullOrWhiteSpace(c.Title) ||
                TasteProfileHelpers.IsJunkTitle(c.Title) ||
                AiRecommendationService.IsTitleExcluded(c.Title, excludedSet) ||
                (profile != null && UserTasteProfileService.IsOwnedOrRated(profile, c.Title, string.Equals(c.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Id, out var pid) ? pid : null, c.MediaType)) ||
                (alreadySelected != null && alreadySelected.Contains(RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(c.Title)))))
            {
                continue;
            }

            // Never let unverified bare Consumet slugs with no rating/votes bypass quality thresholds in fallback mode.
            if (string.Equals(c.Source, "consumet", StringComparison.OrdinalIgnoreCase) &&
                ((minRating > 0 && !c.Rating.HasValue) || (minVotes > 0 && !c.VoteCount.HasValue)))
            {
                continue;
            }

            // Unseeded discover items with zero genre affinity should not pollute personalized fallbacks.
            if (scored.MatchedSeeds.Count == 0 && !scored.IsAnime && scored.GenreAffinity < 0.05 && scored.Score < 30.0)
            {
                continue;
            }

            var itemType = string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
            var genres = scored.Genres.Count > 0 ? scored.Genres : TasteProfileHelpers.MapTmdbGenreIds(c.GenreIds);
            var reasonPrefix = scored.MatchedSeeds.Count > 0
                ? $"Because you liked {string.Join(", ", scored.MatchedSeeds.Take(2))}"
                : $"Top {c.Source} match";
            var ratingNote = c.Rating.HasValue
                ? $" (TMDb ★ {c.Rating.Value:F1}{(c.VoteCount.HasValue ? $", {c.VoteCount.Value} votes" : string.Empty)})"
                : string.Empty;
            var overview = string.IsNullOrWhiteSpace(c.Overview) ? string.Empty : $" — {(c.Overview.Length > 140 ? c.Overview[..140] + "..." : c.Overview)}";

            var item = new RecommendationItem
            {
                Title = c.Title,
                Year = c.Year,
                MediaType = itemType,
                EpisodeCount = scored.EpisodeCount,
                RuntimeMinutes = scored.RuntimeMinutes,
                EpisodeRuntimeMinutes = itemType == "series" ? scored.RuntimeMinutes : null,
                StreamingProviders = scored.StreamingProviders.ToList(),
                AudioInfo = scored.IsAnime ? "Anime / Stream" : "TMDb / Seerr",
                Reason = $"{reasonPrefix}{ratingNote}{overview}",
                PosterUrl = c.PosterUrl,
                Rating = c.Rating,
                VoteCount = c.VoteCount,
                OriginalLanguage = c.OriginalLanguage,
                Genres = genres,
                IsAnime = scored.IsAnime,
                MatchPercent = scored.MatchPercent,
                MetadataSource = c.Source,
                TmdbId = string.Equals(c.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Id, out var id) ? id : null,
                Slug = string.IsNullOrWhiteSpace(c.Slug) ? SeerrBridgeService.ToSlug(c.Title) : c.Slug
            };

            if (!AiRecommendationService.PassesFilters(item, request, config)) continue;
            items.Add(item);
            if (items.Count >= totalCount * 2) break;
        }

        if (items.Count == 0)
        {
            return items;
        }

        return profile != null
            ? AiRecommendationService.SelectWithRatios(items, request, profile, config, totalCount)
            : items.Take(totalCount).ToList();
    }
}
