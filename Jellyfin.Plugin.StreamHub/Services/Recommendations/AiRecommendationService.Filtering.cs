using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class AiRecommendationService
{
    /// <summary>
    /// Parses a JSON array of recommendations from LLM output, tolerating markdown code fences.
    /// </summary>
    public static List<RecommendationItem> ParseRecommendations(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new List<RecommendationItem>();
        }

        var trimmed = rawContent.Trim();
        var startIdx = trimmed.IndexOf('[');
        var endIdx = trimmed.LastIndexOf(']');
        if (startIdx < 0 || endIdx <= startIdx)
        {
            return new List<RecommendationItem>();
        }

        var jsonSlice = trimmed.Substring(startIdx, endIdx - startIdx + 1);
        var items = JsonSerializer.Deserialize<List<RecommendationItem>>(jsonSlice, JsonOptions) ?? new List<RecommendationItem>();
        foreach (var item in items)
        {
            item.Slug = SeerrBridgeService.ToSlug(item.Title);
        }

        return items;
    }

    /// <summary>
    /// Evaluates whether a recommendation item passes SuggestArr-parity quality, year, genre, language, and runtime filters.
    /// </summary>
    public static bool PassesFilters(RecommendationItem item, RecommendationRequest request, PluginConfiguration config)
    {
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
        if (minRating > 0 && item.Rating.HasValue && item.Rating.Value < minRating)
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

        if (!string.IsNullOrWhiteSpace(config.RecommendationExcludedLanguages) && !string.IsNullOrWhiteSpace(item.OriginalLanguage))
        {
            var excludedLangs = config.RecommendationExcludedLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (excludedLangs.Any(l => string.Equals(l, item.OriginalLanguage, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(config.RecommendationExcludedGenres) && item.Genres.Count > 0)
        {
            var excludedGenres = config.RecommendationExcludedGenres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
        var candidates = _tasteService.GetUnwatchedLocalCandidates(
            request.UserId,
            localLibIds,
            localLibNames,
            mediaType,
            config);

        var dismissedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dismissed)
        {
            AddExclusionKeys(dismissedSet, d.Title);
        }

        var minRating = request.MinRating ?? config.RecommendationMinRating;
        var minYear = request.MinYear ?? config.RecommendationMinYear;
        var maxYear = request.MaxYear ?? config.RecommendationMaxYear;

        var filtered = candidates
            .Where(c => !dismissedSet.Contains(c.Title))
            .Where(c => minRating <= 0 || !c.CommunityRating.HasValue || c.CommunityRating.Value >= minRating)
            .Where(c => minYear <= 0 || !c.Year.HasValue || c.Year.Value >= minYear)
            .Where(c => maxYear <= 0 || !c.Year.HasValue || c.Year.Value <= maxYear)
            .OrderByDescending(c => c.CommunityRating ?? 0)
            .ThenByDescending(c => c.Year ?? 0)
            .ToList();

        var selected = new List<RecommendationItem>();
        if (config.EnableAiRecommendations && !string.IsNullOrWhiteSpace(config.OmniRouteApiKey) && filtered.Count > 0)
        {
            var topPool = filtered.Take(40).ToList();
            var promptBuilder = new StringBuilder();
            promptBuilder.AppendLine("Select the best matching unwatched local titles for this user.");
            if (!string.IsNullOrWhiteSpace(request.MoodPrompt))
            {
                promptBuilder.AppendLine($"Mood/Prompt: {request.MoodPrompt}");
            }

            promptBuilder.AppendLine($"User likes: {string.Join(", ", profile.CompletedHits.Take(15))}");
            promptBuilder.AppendLine($"User dropped: {string.Join(", ", profile.DroppedEarly.Take(10))}");
            promptBuilder.AppendLine($"Return JSON array of up to {count} objects with fields: title, reason.");
            promptBuilder.AppendLine("Candidates:");
            foreach (var c in topPool)
            {
                promptBuilder.AppendLine($"- {c.Title} ({c.Year?.ToString() ?? "?"}) [{c.MediaType}] [{c.LibraryName}] Rating:{c.CommunityRating?.ToString("0.0") ?? "?"} Genres:{string.Join("/", c.Genres)}");
            }

            try
            {
                var aiRaw = await _chatClient.CompleteAsync(
                    config,
                    "You are a media recommender. Return ONLY a valid JSON array.",
                    promptBuilder.ToString(),
                    cancellationToken).ConfigureAwait(false);

                using var doc = JsonDocument.Parse(aiRaw);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var title = el.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
                        var reason = el.TryGetProperty("reason", out var rProp) ? rProp.GetString() : null;
                        if (string.IsNullOrWhiteSpace(title))
                        {
                            continue;
                        }

                        var match = topPool.FirstOrDefault(c => string.Equals(c.Title, title.Trim(), StringComparison.OrdinalIgnoreCase))
                            ?? topPool.FirstOrDefault(c => c.Title.Contains(title.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (match != null && selected.All(s => !string.Equals(s.Title, match.Title, StringComparison.OrdinalIgnoreCase)))
                        {
                            selected.Add(MapLocalCandidate(match, reason ?? $"Unwatched in {match.LibraryName}", "local_ai"));
                            if (selected.Count >= count)
                            {
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "AI ranking for local-only recommendations failed; falling back to rating sort.");
            }
        }

        if (selected.Count < count)
        {
            foreach (var c in filtered)
            {
                if (selected.Any(s => string.Equals(s.Title, c.Title, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                selected.Add(MapLocalCandidate(c, $"Unwatched in {c.LibraryName} (Rating {c.CommunityRating?.ToString("0.0") ?? "N/A"})", "local"));
                if (selected.Count >= count)
                {
                    break;
                }
            }
        }

        return new RecommendationResponse
        {
            UserId = profile.UserId,
            Username = profile.Username,
            AnalyzedLibraries = profile.AnalyzedLibraries,
            Items = selected
        };
    }

    private static RecommendationItem MapLocalCandidate(LocalMediaCandidate c, string reason, string metadataSource)
        => new()
        {
            Title = c.Title,
            Year = c.Year,
            MediaType = c.MediaType,
            Genres = c.Genres,
            Rating = c.CommunityRating,
            Reason = reason,
            TmdbId = c.TmdbId,
            MetadataSource = metadataSource
        };

    private static (int TargetMovies, int TargetSeries, int TotalCount) ResolveQuotas(RecommendationRequest request, PluginConfiguration config)
    {
        if (request.MovieCount.HasValue || request.SeriesCount.HasValue)
        {
            var movies = Math.Clamp(request.MovieCount ?? 0, 0, 20);
            var series = Math.Clamp(request.SeriesCount ?? 0, 0, 20);
            var total = Math.Clamp(movies + series, 1, 20);
            return (movies, series, total);
        }

        var count = Math.Clamp(request.Count > 0 ? request.Count : config.RecommendationDefaultCount, 1, 20);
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

            if (!string.IsNullOrWhiteSpace(request.MediaType))
            {
                return request.MediaType.Trim().ToLowerInvariant();
            }

            return "mix_all";
        }

        return string.IsNullOrWhiteSpace(request.MediaType)
            ? (string.IsNullOrWhiteSpace(config.RecommendationDefaultMediaType) ? "mix_all" : config.RecommendationDefaultMediaType)
            : request.MediaType.Trim().ToLowerInvariant();
    }

}
