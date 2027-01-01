using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Ai;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class AiRecommendationService
{
    private const int MaxVerifiedWildcards = 2;
    private const double MinWildcardRating = 6.5;
    private const int MinWildcardVotes = 30;

    private sealed class HybridRerankEnvelope
    {
        public List<HybridPickEntry>? Picks { get; set; }
        public List<HybridWildcardEntry>? Wildcards { get; set; }
    }

    private sealed class HybridPickEntry
    {
        public int Idx { get; set; }
        public string? Reason { get; set; }
    }

    private sealed class HybridWildcardEntry
    {
        public string? Title { get; set; }
        public int? Year { get; set; }
        public string? MediaType { get; set; }
        public string? Reason { get; set; }
    }

    /// <summary>
    /// Grounded 2-stage hybrid Seerr rerank: Stage 1 supplies the top ~60 TasteScorer-ranked, pre-filtered, enriched candidates;
    /// Stage 2 lets OmniRoute pick by integer index + at most 2 strictly verified hidden-gem wildcards.
    /// </summary>
    private async Task<(List<RecommendationItem> Items, string ModelUsed)> RunGroundedHybridSeerrRerankAsync(
        RecommendationRequest request,
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        IReadOnlyList<ScoredDiscoveryCandidate> scoredCandidates,
        HashSet<string> excludedSet,
        int targetCount,
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? franchiseExclusionPatterns = null)
    {
        var modelName = string.IsNullOrWhiteSpace(config.OmniRouteModel) ? "chat-cascade" : config.OmniRouteModel;
        var (effSeriesPct, effAnimePct) = ResolveEffectiveRatios(request, profile, config);
        var pool = BuildBalancedSeerrPool(scoredCandidates, effSeriesPct, effAnimePct, 60);
        var (systemPrompt, userPrompt) = BuildGroundedRerankPrompts(profile, dismissed, pool, targetCount, mediaType, request.MoodPrompt, effSeriesPct, effAnimePct);

        var raw = await _chatClient.CompleteAsync(config, systemPrompt, userPrompt, cancellationToken).ConfigureAwait(false);
        var envelope = ParseHybridRerankEnvelope(raw);
        var selected = new List<RecommendationItem>();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (envelope?.Picks != null)
        {
            foreach (var pick in envelope.Picks)
            {
                if (pick.Idx < 0 || pick.Idx >= pool.Count)
                {
                    continue;
                }

                var cand = pool[pick.Idx];
                var item = MapScoredCandidate(cand, pick.Reason);
                var key = RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(item.Title));
                if (key.Length == 0 || !usedKeys.Add(key))
                {
                    continue;
                }

                if (UserTasteProfileService.IsOwnedOrRated(profile, item.Title, item.TmdbId, item.MediaType) ||
                    IsExcludedByTitleOrFranchise(item.Title, excludedSet, franchiseExclusionPatterns))
                {
                    continue;
                }

                if (PassesFilters(item, request, config))
                {
                    selected.Add(item);
                }
            }
        }

        // Strict verification gate for up to 2 LLM hidden-gem wildcards.
        if (envelope?.Wildcards != null && envelope.Wildcards.Count > 0)
        {
            var wildcardsAdded = 0;
            foreach (var wc in envelope.Wildcards.Take(MaxVerifiedWildcards + 1))
            {
                if (wildcardsAdded >= MaxVerifiedWildcards || string.IsNullOrWhiteSpace(wc.Title))
                {
                    break;
                }

                var wcType = string.Equals(wc.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
                var wcItem = new RecommendationItem
                {
                    Title = wc.Title.Trim(),
                    Year = wc.Year,
                    MediaType = wcType,
                    Reason = string.IsNullOrWhiteSpace(wc.Reason) ? "Hidden-gem wildcard match" : wc.Reason.Trim(),
                    MetadataSource = "llm-wildcard",
                    Slug = SeerrBridgeService.ToSlug(wc.Title)
                };

                await EnrichItemAsync(wcItem, mediaType, config, cancellationToken).ConfigureAwait(false);
                var passesWildcardGate =
                    wcItem.TmdbId.HasValue &&
                    wcItem.Rating.HasValue && wcItem.Rating.Value >= MinWildcardRating &&
                    wcItem.VoteCount.HasValue && wcItem.VoteCount.Value >= MinWildcardVotes &&
                    !UserTasteProfileService.IsOwnedOrRated(profile, wcItem.Title, wcItem.TmdbId, wcItem.MediaType) &&
                    !IsExcludedByTitleOrFranchise(wcItem.Title, excludedSet, franchiseExclusionPatterns) &&
                    PassesFilters(wcItem, request, config);

                if (!passesWildcardGate)
                {
                    _logger.LogDebug("Dropped unverified wildcard '{Title}' (tmdb={Tmdb}, rating={Rating}, votes={Votes})", wcItem.Title, wcItem.TmdbId, wcItem.Rating, wcItem.VoteCount);
                    continue;
                }

                var wcKey = RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(wcItem.Title));
                if (wcKey.Length > 0 && usedKeys.Add(wcKey))
                {
                    wcItem.MatchPercent ??= 84;
                    selected.Add(wcItem);
                    wildcardsAdded++;
                }
            }
        }

        // Backfill strictly in TasteScorer order (never unranked raw fallback).
        foreach (var cand in pool)
        {
            if (selected.Count >= targetCount * 2)
            {
                break;
            }

            var key = RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(cand.Item.Title));
            if (key.Length == 0 || usedKeys.Contains(key))
            {
                continue;
            }

            if (UserTasteProfileService.IsOwnedOrRated(profile, cand.Item.Title, null, cand.Item.MediaType) ||
                IsExcludedByTitleOrFranchise(cand.Item.Title, excludedSet, franchiseExclusionPatterns))
            {
                continue;
            }

            var item = MapScoredCandidate(cand, null);
            if (PassesFilters(item, request, config) && usedKeys.Add(key))
            {
                selected.Add(item);
            }
        }

        var balanced = SelectWithRatios(selected, request, profile, config, targetCount);
        return (balanced, $"{modelName} (grounded-hybrid)");
    }

    private static List<ScoredDiscoveryCandidate> BuildBalancedSeerrPool(
        IReadOnlyList<ScoredDiscoveryCandidate> scoredCandidates,
        int seriesPct,
        int animePct,
        int maxPool)
    {
        if (maxPool <= 0 || scoredCandidates.Count == 0)
        {
            return new List<ScoredDiscoveryCandidate>();
        }

        static int QualityTier(ScoredDiscoveryCandidate c)
        {
            var isMovie = string.Equals(c.Item.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
            var isShortPromo = !isMovie && c.RuntimeMinutes is > 0 and < 15;
            if (isShortPromo)
            {
                return 2;
            }

            if (c.Item.Rating.HasValue && c.Item.Rating.Value < 7.0)
            {
                return 1;
            }

            return 0;
        }

        var ordered = scoredCandidates
            .OrderBy(QualityTier)
            .ThenByDescending(c => c.Score)
            .ToList();

        var movieQuota = seriesPct >= 100 ? 0 : Math.Clamp((int)Math.Round(maxPool * ((100 - seriesPct) / 100.0)), 10, Math.Max(10, maxPool - 10));
        var seriesQuota = Math.Max(0, maxPool - movieQuota);
        var pool = new List<ScoredDiscoveryCandidate>(maxPool);
        var used = new HashSet<ScoredDiscoveryCandidate>(ReferenceEqualityComparer.Instance);
        void AddFrom(IEnumerable<ScoredDiscoveryCandidate> src, int take)
        {
            if (take <= 0)
            {
                return;
            }

            var added = 0;
            foreach (var c in src)
            {
                if (added >= take || pool.Count >= maxPool)
                {
                    break;
                }

                if (used.Add(c))
                {
                    pool.Add(c);
                    added++;
                }
            }
        }

        var moviesAll = ordered.Where(c => string.Equals(c.Item.MediaType, "movie", StringComparison.OrdinalIgnoreCase)).ToList();
        var seriesAll = ordered.Where(c => !string.Equals(c.Item.MediaType, "movie", StringComparison.OrdinalIgnoreCase)).ToList();
        if (movieQuota > 0)
        {
            var animeMovieTake = animePct >= 100 ? movieQuota : (animePct <= 0 ? 0 : Math.Max(0, movieQuota - (int)Math.Ceiling(movieQuota * 0.65)));
            AddFrom(moviesAll.Where(c => !c.IsAnime), movieQuota - animeMovieTake);
            AddFrom(moviesAll.Where(c => c.IsAnime), animeMovieTake);
            AddFrom(moviesAll, movieQuota - pool.Count);
        }

        if (seriesQuota > 0)
        {
            var liveFloor = animePct < 100 ? Math.Min(12, seriesQuota / 3) : 0;
            var animeSeriesTake = animePct >= 100 ? seriesQuota : (animePct <= 0 ? 0 : Math.Clamp((int)Math.Round(seriesQuota * (animePct / 100.0)), Math.Min(6, seriesQuota), Math.Max(0, seriesQuota - liveFloor)));
            AddFrom(seriesAll.Where(c => c.IsAnime), animeSeriesTake);
            AddFrom(seriesAll.Where(c => !c.IsAnime), seriesQuota - animeSeriesTake);
            AddFrom(seriesAll, maxPool - pool.Count);
        }

        if (pool.Count < maxPool)
        {
            AddFrom(ordered, maxPool - pool.Count);
        }

        return pool;
    }

    private static (string SystemPrompt, string UserPrompt) BuildGroundedRerankPrompts(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        IReadOnlyList<ScoredDiscoveryCandidate> pool,
        int targetCount,
        string mediaType,
        string? moodPrompt,
        int effSeriesPct = 70,
        int effAnimePct = 50)
    {
        var estMovies = (int)Math.Round(targetCount * ((100 - effSeriesPct) / 100.0));
        var estSeries = Math.Max(0, targetCount - estMovies);
        var systemPrompt =
            "You are a precision media curator. Pick and explain the best items from the indexed CANDIDATES table. " +
            "Return ONLY valid JSON object (no markdown, no <think> tags): " +
            "{\"picks\":[{\"idx\":0,\"reason\":\"concise 1-2 sentences citing user hits\"}],\"wildcards\":[{\"title\":\"...\",\"year\":2022,\"mediaType\":\"movie|series\",\"reason\":\"...\"}]}. " +
            $"Target mix: ~{estMovies} movies, ~{estSeries} series; ~{effAnimePct}% anime, ~{100 - effAnimePct}% live-action. " +
            "Avoid promotional shorts (<15m runtime) and sequel movies of unwatched franchises. " +
            "Include AT MOST 2 non-owned hidden-gem wildcards (omitting them if unsure). NEVER pick owned/watched/dismissed franchises.";

        var sb = new StringBuilder();
        sb.AppendLine($"User: {profile.Username} | Scope: {mediaType} | SeriesRatio: {effSeriesPct}% | AnimeRatio: {effAnimePct}%");
        if (profile.GenreWeights.Count > 0)
        {
            sb.AppendLine($"TopGenres: {string.Join(", ", profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key))}");
        }
        if (profile.PreferredLanguages.Count > 0)
        {
            sb.AppendLine($"PreferredLanguages: {string.Join(", ", profile.PreferredLanguages.OrderByDescending(kv => kv.Value).Take(4).Select(kv => kv.Key))}");
        }
        if (profile.CompletedHits.Count > 0)
        {
            sb.AppendLine($"LikedHits: {string.Join(", ", profile.CompletedHits.Take(20))}");
        }
        if (profile.DroppedEarly.Count > 0)
        {
            sb.AppendLine($"DroppedEarly: {string.Join(", ", profile.DroppedEarly.Take(10))}");
        }
        if (dismissed.Count > 0)
        {
            sb.AppendLine($"Dismissed: {string.Join(", ", dismissed.Take(20).Select(d => d.Title))}");
        }
        if (!string.IsNullOrWhiteSpace(moodPrompt))
        {
            sb.AppendLine($"Mood: {moodPrompt.Trim()}");
        }

        sb.AppendLine();
        sb.AppendLine("CANDIDATES (idx|title|year|type|rating|votes|run|genres|providers|overview):");
        for (var i = 0; i < pool.Count; i++)
        {
            var c = pool[i];
            var ov = string.IsNullOrWhiteSpace(c.Item.Overview) ? "" : (c.Item.Overview.Length > 100 ? c.Item.Overview[..100].Replace('\n', ' ') : c.Item.Overview.Replace('\n', ' '));
            var typeTag = c.IsAnime ? (c.Item.MediaType == "movie" ? "anime_movie" : "anime_tv") : (c.Item.MediaType == "movie" ? "movie" : "tv");
            sb.AppendLine($"{i}|{c.Item.Title}|{c.Item.Year?.ToString() ?? "?"}|{typeTag}|{c.Item.Rating?.ToString("0.0") ?? "?"}|{c.Item.VoteCount?.ToString() ?? "?"}|{c.RuntimeMinutes?.ToString() ?? "?"}|{string.Join("/", c.Genres.Take(4))}|{string.Join("/", c.StreamingProviders.Take(3))}|{ov}");
        }

        return (systemPrompt, sb.ToString());
    }

    private static HybridRerankEnvelope? ParseHybridRerankEnvelope(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var jsonSlice = LlmJsonExtractor.ExtractBalancedJsonArrayOrObject(raw);
        if (string.IsNullOrWhiteSpace(jsonSlice))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HybridRerankEnvelope>(jsonSlice, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static RecommendationItem MapScoredCandidate(ScoredDiscoveryCandidate scored, string? customReason)
    {
        var c = scored.Item;
        var itemType = string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
        var reason = !string.IsNullOrWhiteSpace(customReason)
            ? customReason.Trim()
            : (scored.MatchedSeeds.Count > 0
                ? $"Because you liked {string.Join(", ", scored.MatchedSeeds.Take(2))} (TMDb ★ {c.Rating?.ToString("0.0") ?? "?"})"
                : $"Top {c.Source} taste match (TMDb ★ {c.Rating?.ToString("0.0") ?? "?"})");
        return new RecommendationItem
        {
            Title = c.Title,
            Year = c.Year,
            MediaType = itemType,
            EpisodeCount = scored.EpisodeCount,
            RuntimeMinutes = scored.RuntimeMinutes,
            EpisodeRuntimeMinutes = itemType == "series" ? scored.RuntimeMinutes : null,
            StreamingProviders = scored.StreamingProviders.ToList(),
            AudioInfo = scored.IsAnime ? "Anime / Stream" : "TMDb / Seerr",
            Reason = reason,
            PosterUrl = c.PosterUrl,
            Rating = c.Rating,
            VoteCount = c.VoteCount,
            OriginalLanguage = c.OriginalLanguage,
            Genres = scored.Genres.Count > 0 ? scored.Genres.ToList() : TasteProfileHelpers.MapTmdbGenreIds(c.GenreIds),
            IsAnime = scored.IsAnime,
            MatchPercent = scored.MatchPercent,
            MetadataSource = c.Source,
            TmdbId = string.Equals(c.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Id, out var id) ? id : null,
            Slug = string.IsNullOrWhiteSpace(c.Slug) ? SeerrBridgeService.ToSlug(c.Title) : c.Slug
        };
    }

    internal static bool HasNonDefaultFilterOverrides(EveningFeedRequest request)
    {
        var mt = (request.MediaType ?? "mix_all").Trim().ToLowerInvariant();
        return !string.IsNullOrWhiteSpace(request.MoodPrompt)
               || (mt.Length > 0 && mt != "mix_all")
               || request.MinRating.HasValue
               || request.MinVoteCount.HasValue
               || request.MinYear.HasValue
               || request.MaxYear.HasValue
               || !string.IsNullOrWhiteSpace(request.ExcludedGenres)
               || !string.IsNullOrWhiteSpace(request.ExcludedLanguages)
               || !string.IsNullOrWhiteSpace(request.ExcludedTags)
               || request.SeriesRatioPct.HasValue
               || request.AnimeRatioPct.HasValue
               || (request.LibraryIds is { Count: > 0 })
               || (request.LibraryNames is { Count: > 0 })
               || (request.LocalLibraryIds is { Count: > 0 })
               || (request.LocalLibraryNames is { Count: > 0 });
    }
}
