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
        CancellationToken cancellationToken)
    {
        var modelName = string.IsNullOrWhiteSpace(config.OmniRouteModel) ? "chat-cascade" : config.OmniRouteModel;
        var pool = scoredCandidates.Take(60).ToList();
        var (systemPrompt, userPrompt) = BuildGroundedRerankPrompts(profile, dismissed, pool, targetCount, mediaType, request.MoodPrompt);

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
                    IsTitleExcluded(item.Title, excludedSet))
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
                    !IsTitleExcluded(wcItem.Title, excludedSet) &&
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
                IsTitleExcluded(cand.Item.Title, excludedSet))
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

    private static (string SystemPrompt, string UserPrompt) BuildGroundedRerankPrompts(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        IReadOnlyList<ScoredDiscoveryCandidate> pool,
        int targetCount,
        string mediaType,
        string? moodPrompt)
    {
        var systemPrompt =
            "You are a precision media curator. Pick and explain the best items from the indexed CANDIDATES table. " +
            "Return ONLY valid JSON object (no markdown, no <think> tags): " +
            "{\"picks\":[{\"idx\":0,\"reason\":\"concise 1-2 sentences citing user hits\"}],\"wildcards\":[{\"title\":\"...\",\"year\":2022,\"mediaType\":\"movie|series\",\"reason\":\"...\"}]}. " +
            $"Pick up to {targetCount} items by integer idx matching the user's mix of movies, live-action series, and anime. " +
            "Include AT MOST 2 non-owned hidden-gem wildcards (omitting them if unsure). NEVER pick owned/watched/dismissed franchises.";

        var sb = new StringBuilder();
        sb.AppendLine($"User: {profile.Username} | Scope: {mediaType} | SeriesRatio: {(int)Math.Round(profile.SeriesAffinityRatio * 100)}% | AnimeRatio: {(int)Math.Round(profile.AnimeAffinityRatio * 100)}%");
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
