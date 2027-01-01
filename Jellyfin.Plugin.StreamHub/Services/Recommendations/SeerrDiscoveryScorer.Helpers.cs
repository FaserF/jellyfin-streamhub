using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

    internal static List<(int TmdbId, string MediaType, string Title)> SelectSeedsForScope(
        UserTasteProfile profile,
        bool includeMovies,
        bool includeSeries,
        bool animeOnly,
        int maxSeeds)
    {
        if (profile.DiverseSeeds.Count > 0)
        {
            var eligible = profile.DiverseSeeds
                .Where(s =>
                {
                    var isMovie = string.Equals(s.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
                    if (!((isMovie && includeMovies) || (!isMovie && includeSeries))) return false;
                    return !animeOnly || s.IsAnime;
                })
                .ToList();

            var selected = new List<(int TmdbId, string MediaType, string Title)>();
            var usedFranchises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in new[] { "top", "recent", "genre" })
            {
                foreach (var s in eligible.Where(x => string.Equals(x.Slot, slot, StringComparison.OrdinalIgnoreCase)))
                {
                    if (selected.Count >= maxSeeds) break;
                    var fKey = FranchiseMatcher.CanonicalizeFranchiseKey(s.Title);
                    if (fKey.Length >= 4 && !usedFranchises.Add(fKey)) continue;
                    if (!selected.Any(x => x.TmdbId == s.TmdbId && string.Equals(x.MediaType, s.MediaType, StringComparison.OrdinalIgnoreCase)))
                    {
                        selected.Add((s.TmdbId, s.MediaType, s.Title));
                    }
                }
            }

            foreach (var s in eligible)
            {
                if (selected.Count >= maxSeeds) break;
                var fKey = FranchiseMatcher.CanonicalizeFranchiseKey(s.Title);
                if (fKey.Length >= 4 && !usedFranchises.Add(fKey)) continue;
                if (!selected.Any(x => x.TmdbId == s.TmdbId && string.Equals(x.MediaType, s.MediaType, StringComparison.OrdinalIgnoreCase)))
                {
                    selected.Add((s.TmdbId, s.MediaType, s.Title));
                }
            }

            return selected;
        }

        var fallback = new List<(int TmdbId, string MediaType, string Title)>();
        if (includeMovies) fallback.AddRange(profile.SeedTmdbItems.Where(s => s.MediaType == "movie").Take(6));
        if (includeSeries) fallback.AddRange(profile.SeedTmdbItems.Where(s => s.MediaType != "movie").Take(maxSeeds));
        return fallback.Take(maxSeeds).ToList();
    }

    private List<Task<(double Bonus, IReadOnlyList<AnimeDiscoverItem> Items)>> BuildDiscoverTasks(
        bool includeMovies,
        bool includeSeries,
        bool animeOnly,
        bool includeAnime,
        IReadOnlyList<string> topGenreNames,
        int minEraYear,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var tasks = new List<Task<(double Bonus, IReadOnlyList<AnimeDiscoverItem> Items)>>();
        if (includeMovies && !animeOnly)
        {
            tasks.Add(FetchDiscoverAsync("movie", config, cancellationToken, 1, null, null, null, null, "popularity.desc", 0.0));
            foreach (var id in topGenreNames.Select(g => CanonicalGenreToTmdbMovieId.TryGetValue(g, out var gid) ? (int?)gid : null).Where(x => x.HasValue).Take(3))
            {
                tasks.Add(FetchDiscoverAsync("movie", config, cancellationToken, 1, id!.Value.ToString(CultureInfo.InvariantCulture), minEraYear, 7.3, null, "vote_average.desc", 4.0));
            }
        }

        if (includeSeries && !animeOnly)
        {
            tasks.Add(FetchDiscoverAsync("tv", config, cancellationToken, 1, null, null, null, null, "popularity.desc", 0.0));
            foreach (var id in topGenreNames.Select(g => CanonicalGenreToTmdbTvId.TryGetValue(g, out var gid) ? (int?)gid : null).Where(x => x.HasValue).Take(3))
            {
                tasks.Add(FetchDiscoverAsync("tv", config, cancellationToken, 1, id!.Value.ToString(CultureInfo.InvariantCulture), minEraYear, 7.2, null, "vote_average.desc", 4.0));
            }
        }

        if (includeAnime)
        {
            if (includeSeries)
            {
                tasks.Add(FetchDiscoverAsync("tv", config, cancellationToken, 1, "16", minEraYear, 7.3, "ja", "vote_average.desc", 4.0));
                tasks.Add(FetchDiscoverAsync("tv", config, cancellationToken, 2, "16", minEraYear, 7.3, "ja", "popularity.desc", 3.0));
            }

            if (includeMovies)
            {
                tasks.Add(FetchDiscoverAsync("movie", config, cancellationToken, 1, "16", minEraYear, 7.3, "ja", "vote_average.desc", 4.0));
                tasks.Add(FetchDiscoverAsync("movie", config, cancellationToken, 2, "16", minEraYear, 7.3, "ja", "popularity.desc", 3.0));
            }
        }

        return tasks;
    }

    internal static string BuildMultiSignalReason(ScoredDiscoveryCandidate scored, UserTasteProfile? profile)
    {
        var signals = new List<string>();
        var genres = scored.Genres.Count > 0 ? scored.Genres : TasteProfileHelpers.MapTmdbGenreIds(scored.Item.GenreIds);
        if (profile != null && profile.GenreWeights.Count > 0 && genres.Count > 0)
        {
            var matchedGenres = genres
                .Where(g => !string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase) &&
                            TasteProfileHelpers.ExpandCanonicalGenres(new[] { g }).Any(cg => profile.GenreWeights.ContainsKey(cg)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();
            if (matchedGenres.Count > 0)
            {
                signals.Add($"Matches {string.Join("/", matchedGenres)}");
            }
        }

        if (profile?.P25Year is double p25 && profile.P75Year is double p75 &&
            scored.Item.Year is int yr && yr >= (int)Math.Floor(p25) - 2 && yr <= (int)Math.Ceiling(p75) + 2)
        {
            signals.Add($"{yr} fits your {(int)Math.Floor(p25)}–{(int)Math.Ceiling(p75)} era");
        }

        if (scored.MatchedPeople.Count > 0)
        {
            signals.Add($"Features {string.Join(", ", scored.MatchedPeople.Take(2))}");
        }

        if (scored.MatchedSeeds.Count > 0)
        {
            var seedList = string.Join(", ", scored.MatchedSeeds.Take(3));
            signals.Add(scored.MatchedSeeds.Count >= 2 ? $"Multi-seed overlap: {seedList}" : $"Similar to {seedList}");
        }

        var prefix = signals.Count > 0 ? string.Join(" · ", signals) : $"Top {scored.Item.Source} taste match";
        var ratingNote = scored.Item.Rating.HasValue
            ? $" (TMDb ★ {scored.Item.Rating.Value:F1}{(scored.Item.VoteCount.HasValue ? $", {scored.Item.VoteCount.Value} votes" : string.Empty)})"
            : string.Empty;
        var overview = string.IsNullOrWhiteSpace(scored.Item.Overview)
            ? string.Empty
            : $" — {(scored.Item.Overview.Length > 130 ? scored.Item.Overview[..130] + "..." : scored.Item.Overview)}";
        return $"{prefix}{ratingNote}{overview}";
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
        UserTasteProfile? profile = null,
        IReadOnlyCollection<string>? franchiseExclusionPatterns = null)
    {
        var items = new List<RecommendationItem>();
        var deferredSingleSeed = new List<RecommendationItem>();
        var soleSeedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var usedFranchises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var minRating = request.MinRating ?? config.RecommendationMinRating;
        var minVotes = request.MinVoteCount ?? config.RecommendationMinVoteCount;

        foreach (var scored in candidates.OrderByDescending(c => c.Score))
        {
            var c = scored.Item;
            if (string.IsNullOrWhiteSpace(c.Title) ||
                TasteProfileHelpers.IsJunkTitle(c.Title) ||
                AiRecommendationService.IsExcludedByTitleOrFranchise(c.Title, excludedSet, franchiseExclusionPatterns) ||
                (profile != null && UserTasteProfileService.IsOwnedOrRated(profile, c.Title, string.Equals(c.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Id, out var pid) ? pid : null, c.MediaType)) ||
                (alreadySelected != null && alreadySelected.Contains(RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(c.Title)))))
            {
                continue;
            }

            if (string.Equals(c.Source, "consumet", StringComparison.OrdinalIgnoreCase) &&
                ((minRating > 0 && !c.Rating.HasValue) || (minVotes > 0 && !c.VoteCount.HasValue)))
            {
                continue;
            }

            if (scored.MatchedSeeds.Count == 0 && !scored.IsAnime && scored.GenreAffinity < 0.05 && scored.Score < 30.0)
            {
                continue;
            }

            var fKey = FranchiseMatcher.CanonicalizeFranchiseKey(c.Title);
            if (fKey.Length > 0 && usedFranchises.Contains(fKey))
            {
                continue;
            }

            var itemType = string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
            var genres = scored.Genres.Count > 0 ? scored.Genres : TasteProfileHelpers.MapTmdbGenreIds(c.GenreIds);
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
                Reason = BuildMultiSignalReason(scored, profile),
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
            if (fKey.Length > 0) usedFranchises.Add(fKey);

            // Soft cap: at most 2 items whose sole matched seed is the same show before consulting alternatives.
            if (scored.MatchedSeeds.Count == 1)
            {
                var soleSeed = scored.MatchedSeeds.First();
                var cur = soleSeedCounts.GetValueOrDefault(soleSeed, 0);
                if (cur >= 2)
                {
                    deferredSingleSeed.Add(item);
                    continue;
                }

                soleSeedCounts[soleSeed] = cur + 1;
            }

            items.Add(item);
            if (items.Count >= totalCount * 2) break;
        }

        if (items.Count < totalCount && deferredSingleSeed.Count > 0)
        {
            items.AddRange(deferredSingleSeed.Take((totalCount * 2) - items.Count));
        }

        if (items.Count == 0)
        {
            return items;
        }

        var selected = profile != null
            ? AiRecommendationService.SelectWithRatios(items, request, profile, config, totalCount)
            : items.Take(totalCount).ToList();
        return FranchiseMatcher.EnforceOnePerFranchise(selected, x => x.Title, totalCount);
    }
}
