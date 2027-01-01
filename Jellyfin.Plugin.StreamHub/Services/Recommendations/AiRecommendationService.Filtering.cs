using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    /// <summary>
    /// Parses a JSON array (or object wrapper like <c>{"recommendations":[...]}</c>) of recommendations from LLM output,
    /// delegating think-tag and code-fence cleanup to <see cref="LlmJsonExtractor"/>.
    /// </summary>
    public static List<RecommendationItem> ParseRecommendations(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new List<RecommendationItem>();
        }

        var cleaned = LlmJsonExtractor.CleanMessageContent(rawContent);
        var jsonSlice = ExtractJsonArraySlice(cleaned) ?? LlmJsonExtractor.ExtractBalancedJsonArrayOrObject(rawContent);
        if (string.IsNullOrWhiteSpace(jsonSlice))
        {
            return new List<RecommendationItem>();
        }

        try
        {
            var items = JsonSerializer.Deserialize<List<RecommendationItem>>(jsonSlice, JsonOptions);
            if (items != null)
            {
                return FinalizeParsedItems(items);
            }
        }
        catch (JsonException)
        {
            // Fall through to resilient per-element parsing below.
        }

        var recovered = new List<RecommendationItem>();
        try
        {
            using var doc = JsonDocument.Parse(jsonSlice, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    try
                    {
                        var item = el.Deserialize<RecommendationItem>(JsonOptions);
                        if (item != null && !string.IsNullOrWhiteSpace(item.Title))
                        {
                            recovered.Add(item);
                        }
                    }
                    catch (JsonException)
                    {
                        // Skip invalid element without losing the rest of the response.
                    }
                }
            }
        }
        catch (JsonException)
        {
            return new List<RecommendationItem>();
        }

        return FinalizeParsedItems(recovered);
    }

    private static string? ExtractJsonArraySlice(string cleaned)
    {
        var objStart = cleaned.IndexOf('{');
        var arrStart = cleaned.IndexOf('[');
        if (objStart >= 0 && (arrStart < 0 || objStart < arrStart))
        {
            var objEnd = cleaned.LastIndexOf('}');
            if (objEnd > objStart)
            {
                var objSlice = cleaned.Substring(objStart, objEnd - objStart + 1);
                try
                {
                    using var doc = JsonDocument.Parse(objSlice, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var key in new[] { "recommendations", "items", "results", "data", "picks" })
                        {
                            if (doc.RootElement.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Array)
                            {
                                return prop.GetRawText();
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    // Fall back to direct array slicing below.
                }
            }
        }

        if (arrStart < 0)
        {
            return null;
        }

        var arrEnd = cleaned.LastIndexOf(']');
        return arrEnd > arrStart ? cleaned.Substring(arrStart, arrEnd - arrStart + 1) : null;
    }

    private static List<RecommendationItem> FinalizeParsedItems(List<RecommendationItem> items)
    {
        var result = new List<RecommendationItem>(items.Count);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Title))
            {
                continue;
            }

            item.Title = item.Title.Trim();
            item.Slug = SeerrBridgeService.ToSlug(item.Title);
            result.Add(item);
        }

        return result;
    }

    /// <summary>
    /// Evaluates whether a recommendation item passes quality, noise-genre, year, genre, language, and runtime filters.
    /// </summary>
    public static bool PassesFilters(RecommendationItem item, RecommendationRequest request, PluginConfiguration config)
    {
        if (TasteProfileHelpers.IsJunkTitle(item.Title))
        {
            return false;
        }

        if (TasteProfileHelpers.HasUnrequestedNoiseGenre(item.Genres, request.MoodPrompt))
        {
            return false;
        }

        var scope = (request.MediaType ?? string.Empty).Trim().ToLowerInvariant();
        var itemType = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
        if (scope is "movies" or "anime_movies" && itemType != "movie")
        {
            return false;
        }

        if (scope is "series" or "anime_series" && itemType != "series")
        {
            return false;
        }

        if (scope is "anime_movies" or "anime_series" or "anime_mix" && !item.IsAnime &&
            !string.Equals(item.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var minRating = request.MinRating ?? config.RecommendationMinRating;
        var isLocalUnrated = string.Equals(item.MetadataSource, "local", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(item.MetadataSource, "local_ai", StringComparison.OrdinalIgnoreCase);
        if (minRating > 0 && ((!item.Rating.HasValue && !isLocalUnrated) || (item.Rating.HasValue && item.Rating.Value < minRating)))
        {
            return false;
        }

        var minVotes = request.MinVoteCount ?? config.RecommendationMinVoteCount;
        if (minVotes > 0 && item.VoteCount.HasValue && item.VoteCount.Value < minVotes)
        {
            return false;
        }

        var minYear = request.MinYear ?? config.RecommendationMinYear;
        if (minYear > 0 && (!item.Year.HasValue || item.Year.Value < minYear))
        {
            return false;
        }

        var maxYear = request.MaxYear ?? config.RecommendationMaxYear;
        if (maxYear > 0 && item.Year.HasValue && item.Year.Value > maxYear)
        {
            return false;
        }

        if (config.RecommendationMaxRuntimeMinutes > 0 && item.RuntimeMinutes.HasValue && item.RuntimeMinutes.Value > config.RecommendationMaxRuntimeMinutes)
        {
            return false;
        }

        var combinedExcludedLangs = string.Join(',',
            new[] { config.RecommendationExcludedLanguages, request.ExcludedLanguages }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(combinedExcludedLangs) && !string.IsNullOrWhiteSpace(item.OriginalLanguage))
        {
            var excludedLangs = combinedExcludedLangs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (excludedLangs.Any(l => string.Equals(l, item.OriginalLanguage, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        var combinedExcludedGenres = string.Join(',',
            new[] { config.RecommendationExcludedGenres, request.ExcludedGenres }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(combinedExcludedGenres) && item.Genres.Count > 0)
        {
            var excludedGenres = combinedExcludedGenres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (item.Genres.Any(g => excludedGenres.Any(eg => g.Contains(eg, StringComparison.OrdinalIgnoreCase))))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<RecommendationResponse> GenerateLocalOnlyAsync(
        RecommendationRequest request,
        UserTasteProfile profile,
        IReadOnlyCollection<DismissedTitleEntry> dismissed,
        int count,
        int targetMovies,
        int targetSeries,
        string mediaType,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var localLibIds = request.LocalLibraryIds ?? request.LibraryIds;
        var localLibNames = request.LocalLibraryNames ?? request.LibraryNames;
        var excludeInProgress = request.ExcludeInProgress ?? config.RecommendationExcludeInProgress;
        var enableEarlyDropPenalty = request.EnableEarlyDropPenalty ?? config.RecommendationEnableEarlyDropPenalty;
        var rawCandidates = _tasteService.GetUnwatchedLocalCandidates(
            request.UserId,
            localLibIds,
            localLibNames,
            mediaType,
            config,
            profile.StartedSeriesIds,
            profile.SeriesEpisodeCounts,
            request.ExcludedTags,
            excludeInProgress);

        // Deduplicate mirror libraries (e.g. Emby/Silo) preferring primary libraries via ProportionalLibraryWeighter.
        var specLookup = new Dictionary<RecommendationCandidate, LocalMediaCandidate>(ReferenceEqualityComparer.Instance);
        var specCandidates = rawCandidates.Select(c =>
        {
            var sc = new RecommendationCandidate
            {
                Title = c.Title,
                MediaType = string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series",
                Rating = c.CommunityRating,
                Genres = c.Genres,
                TmdbId = c.TmdbId,
                IsLocalLibrary = c.IsLocalLibrary,
                IsAnime = c.IsAnime,
                LibraryId = c.LibraryId,
                LibraryName = c.LibraryName
            };
            specLookup[sc] = c;
            return sc;
        }).ToList();
        var candidates = ProportionalLibraryWeighter.DeduplicateCandidatesByLibraryPriority(specCandidates, profile.LibraryModes, profile.LibraryShares)
            .Select(sc => specLookup[sc])
            .ToList();

        var excludedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dismissed)
        {
            AddExclusionKeys(excludedSet, d.Title);
        }

        var minRating = request.MinRating ?? config.RecommendationMinRating;
        var minYear = request.MinYear ?? config.RecommendationMinYear;
        var maxYear = request.MaxYear ?? config.RecommendationMaxYear;
        var hasExplicitQuotas = request.MovieCount.HasValue || request.SeriesCount.HasValue;

        var resolvedMinEpisodes = request.MinEpisodes > 0 ? request.MinEpisodes : config.RecommendationDefaultMinEpisodes;
        var userPrefs = _preferencesStore?.GetPreferences(request.UserId);
        var syncExclusions = _syncExclusionReader?.ReadExclusions(config) ?? SyncExclusions.Empty;
        var (_, localEffAnimePct) = ResolveEffectiveRatios(request, profile, config);
        var franchisePatterns = FranchiseMatcher.BuildFranchisePatterns(dismissed);
        var scored = candidates
            .Where(c => !IsExcludedByTitleOrFranchise(c.Title, excludedSet, franchisePatterns) && !syncExclusions.IsExcluded(c.Title, c.TmdbId))
            .Where(c => localEffAnimePct != 0 || !c.IsAnime)
            .Where(c => !TasteProfileHelpers.HasUnrequestedNoiseGenre(c.Genres, request.MoodPrompt))
            .Where(c => minRating <= 0 || !c.CommunityRating.HasValue || c.CommunityRating.Value >= minRating)
            .Where(c => minYear <= 0 || !c.Year.HasValue || c.Year.Value >= minYear)
            .Where(c => maxYear <= 0 || !c.Year.HasValue || c.Year.Value <= maxYear)
            .Select(c => (Candidate: c, Score: ScoreLocalCandidate(c, profile, resolvedMinEpisodes, enableEarlyDropPenalty, userPrefs)))
            .Where(x => PassesFilters(MapLocalCandidate(x.Candidate, string.Empty, "local"), request, config))
            .OrderByDescending(x => x.Score)
            .ToList();

        var localMatchMap = new Dictionary<Guid, int>();
        if (scored.Count > 0)
        {
            var minS = scored.Min(x => x.Score);
            var maxS = scored.Max(x => x.Score);
            var spanS = maxS - minS;
            foreach (var x in scored)
            {
                localMatchMap[x.Candidate.ItemId] = spanS > 0.001
                    ? (int)Math.Round(Math.Clamp(62.0 + (((x.Score - minS) / spanS) * 35.0), 50.0, 99.0))
                    : 82;
            }
        }

        var selected = new List<RecommendationItem>();
        var modelUsed = "local-taste-scored";
        var hasOmniKey = !string.IsNullOrWhiteSpace(OmniRouteChatClient.ResolveApiKey(config));
        var (effSeriesPct, effAnimePct) = ResolveEffectiveRatios(request, profile, config);

        if (config.EnableAiRecommendations && hasOmniKey && scored.Count > 0)
        {
            var topPool = BuildBalancedLocalPool(scored.Select(x => x.Candidate).ToList(), hasExplicitQuotas, targetMovies, targetSeries, 60, effSeriesPct, effAnimePct);
            var promptBuilder = new StringBuilder();
            promptBuilder.AppendLine($"Select the best matching unwatched local titles for user '{profile.Username}'.");
            if (hasExplicitQuotas)
            {
                promptBuilder.AppendLine($"STRICT QUOTA: Select {targetMovies} movies ([movie]) and {targetSeries} series ([tv]).");
            }
            else
            {
                var estMovies = (int)Math.Round(count * ((100 - effSeriesPct) / 100.0));
                promptBuilder.AppendLine($"Target mix: ~{estMovies} movies ([movie]) and ~{count - estMovies} series ([series]), ~{effAnimePct}% anime and ~{100 - effAnimePct}% live-action.");
            }

            if (!string.IsNullOrWhiteSpace(request.MoodPrompt))
            {
                promptBuilder.AppendLine($"Mood/Prompt: {request.MoodPrompt}");
            }

            if (profile.GenreWeights.Count > 0)
            {
                promptBuilder.AppendLine($"Top genres: {string.Join(", ", profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key))}");
            }

            promptBuilder.AppendLine($"Anime ratio: {(int)Math.Round(profile.AnimeAffinityRatio * 100)}%");
            promptBuilder.AppendLine($"User likes: {string.Join(", ", profile.CompletedHits.Take(20))}");
            promptBuilder.AppendLine($"User dropped: {string.Join(", ", profile.DroppedEarly.Take(10))}");
            promptBuilder.AppendLine($"Return ONLY a JSON array of up to {count} objects with fields: title, reason.");
            promptBuilder.AppendLine("Candidates:");
            foreach (var c in topPool)
            {
                promptBuilder.AppendLine($"- {c.Title} ({c.Year?.ToString() ?? "?"}) [{c.MediaType}] [{c.LibraryName}] Rating:{c.CommunityRating?.ToString("0.0") ?? "?"} Genres:{string.Join("/", c.Genres)}");
            }

            try
            {
                var aiRaw = await _chatClient.CompleteAsync(
                    config,
                    "You are an expert media recommender. Return ONLY a valid JSON array with no markdown or <think> tags.",
                    promptBuilder.ToString(),
                    cancellationToken).ConfigureAwait(false);

                var parsed = ParseRecommendations(aiRaw);
                foreach (var pick in parsed)
                {
                    var match = topPool.FirstOrDefault(c => string.Equals(NormalizeTitleKey(c.Title), NormalizeTitleKey(pick.Title), StringComparison.OrdinalIgnoreCase))
                        ?? topPool.FirstOrDefault(c => c.Title.Contains(pick.Title, StringComparison.OrdinalIgnoreCase));
                    if (match != null && selected.All(s => !string.Equals(NormalizeTitleKey(s.Title), NormalizeTitleKey(match.Title), StringComparison.OrdinalIgnoreCase)))
                    {
                        selected.Add(MapLocalCandidate(match, string.IsNullOrWhiteSpace(pick.Reason) ? $"Unwatched in {match.LibraryName}" : pick.Reason, "local_ai"));
                    }
                }

                selected = SelectWithQuotas(selected, request, targetMovies, targetSeries, count, profile, config);
                if (selected.Count > 0)
                {
                    modelUsed = $"local-taste-ai ({(string.IsNullOrWhiteSpace(config.OmniRouteModel) ? "chat-cascade" : config.OmniRouteModel)})";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "AI ranking for local-only recommendations failed; falling back to taste score sort.");
            }
        }

        var existingKeys = new HashSet<string>(selected.Select(s => NormalizeTitleKey(s.Title)), StringComparer.OrdinalIgnoreCase);
        var fallbackItems = scored
            .Where(x => !existingKeys.Contains(NormalizeTitleKey(x.Candidate.Title)))
            .Select(x =>
            {
                var mapped = MapLocalCandidate(
                    x.Candidate,
                    $"Unwatched in {x.Candidate.LibraryName} (★ {x.Candidate.CommunityRating?.ToString("0.0") ?? "N/A"}, taste score {x.Score:0.0})",
                    "local");
                if (localMatchMap.TryGetValue(x.Candidate.ItemId, out var mp)) mapped.MatchPercent = mp;
                return mapped;
            })
            .ToList();

        if (!hasExplicitQuotas)
        {
            // Run final 4-quadrant RatioQuotaSelector across AI picks (first) + taste-scored fallback so movies/live-action are never starved.
            selected = SelectWithRatios(selected.Concat(fallbackItems).ToList(), request, profile, config, count);
        }
        else if (selected.Count < count)
        {
            var remMovies = Math.Max(0, targetMovies - selected.Count(i => string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
            var remSeries = Math.Max(0, targetSeries - selected.Count(i => !string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
            selected.AddRange(SelectWithQuotas(fallbackItems, request, remMovies, remSeries, count - selected.Count, profile, config));
        }

        foreach (var item in selected)
        {
            if (!item.MatchPercent.HasValue && item.ItemId.HasValue && localMatchMap.TryGetValue(item.ItemId.Value, out var mp))
            {
                item.MatchPercent = mp;
            }
        }

        return new RecommendationResponse
        {
            UserId = profile.UserId,
            Username = profile.Username,
            AnalyzedLibraries = profile.AnalyzedLibraries,
            Items = selected,
            ModelUsed = modelUsed,
            TasteSummary = BuildTasteSummary(profile),
            GeneratedAtUtc = DateTime.UtcNow
        };
    }

    private static (int TargetMovies, int TargetSeries, int TotalCount) ResolveQuotas(RecommendationRequest request, PluginConfiguration config)
    {
        if (request.MovieCount.HasValue || request.SeriesCount.HasValue)
        {
            var movies = Math.Clamp(request.MovieCount ?? 0, 0, 24);
            var series = Math.Clamp(request.SeriesCount ?? 0, 0, 24);
            var total = Math.Clamp(movies + series, 1, 24);
            return (movies, series, total);
        }

        var count = Math.Clamp(request.Count > 0 ? request.Count : config.RecommendationDefaultCount, 1, 24);
        return (count, count, count);
    }

    private static string ResolveMediaType(RecommendationRequest request, PluginConfiguration config, int targetMovies, int targetSeries)
    {
        if (request.MovieCount.HasValue || request.SeriesCount.HasValue)
        {
            if (targetMovies > 0 && targetSeries == 0)
            {
                return string.Equals(request.MediaType, "anime_movies", StringComparison.OrdinalIgnoreCase) ? "anime_movies" : "movies";
            }

            if (targetSeries > 0 && targetMovies == 0)
            {
                return string.Equals(request.MediaType, "anime_series", StringComparison.OrdinalIgnoreCase) ? "anime_series" : "series";
            }

            return !string.IsNullOrWhiteSpace(request.MediaType) ? request.MediaType.Trim().ToLowerInvariant() : "mix_all";
        }

        return string.IsNullOrWhiteSpace(request.MediaType)
            ? (string.IsNullOrWhiteSpace(config.RecommendationDefaultMediaType) ? "mix_all" : config.RecommendationDefaultMediaType)
            : request.MediaType.Trim().ToLowerInvariant();
    }
}
