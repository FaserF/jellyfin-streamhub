using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
            TopGenres = profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key).ToList()
        };

    private static HashSet<string> BuildExclusionSet(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        PluginConfiguration config,
        bool excludeInProgress = true)
    {
        var excludedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pokemon",
            "pokémon"
        };

        var titleSources = profile.AllOwnedTitles.Concat(dismissed.Select(d => d.Title));
        if (excludeInProgress)
        {
            titleSources = titleSources.Concat(profile.InProgressTitles.Select(StripBracketSuffix));
        }

        foreach (var raw in titleSources)
        {
            AddExclusionKeys(excludedSet, raw);
        }

        if (!string.IsNullOrWhiteSpace(config.ConsumetSubscribedShows))
        {
            foreach (var slug in config.ConsumetSubscribedShows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var readable = Regex.Replace(slug, @"-\d+$", string.Empty).Replace('-', ' ').Trim();
                AddExclusionKeys(excludedSet, readable);
            }
        }

        if (!string.IsNullOrWhiteSpace(config.ConsumetExcludedShows))
        {
            foreach (var excludedToken in config.ConsumetExcludedShows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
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
    /// Computes a composite taste score for an unwatched local item so empty-metadata 10.0 flukes cannot outrank acclaimed genre matches.
    /// </summary>
    public static double ScoreLocalCandidate(
        LocalMediaCandidate candidate,
        UserTasteProfile profile,
        int minEpisodes,
        bool enableEarlyDropPenalty = true)
    {
        // Shrink unverified local ratings toward 6.9 so 10.0 flukes with no metadata lose to proven 8.5 matches.
        var hasMetadata = candidate.Genres.Count > 0 && !string.IsNullOrWhiteSpace(candidate.Overview);
        var effectiveVotes = hasMetadata && candidate.TmdbId.HasValue ? 200 : (candidate.Genres.Count > 0 ? 60 : 15);
        var bayesian = TasteProfileHelpers.BayesianRating(candidate.CommunityRating, effectiveVotes, priorMean: 6.8, confidenceVotes: 180.0);

        var genreAffinity = TasteProfileHelpers.ComputeGenreAffinity(candidate.Genres, profile.GenreWeights);
        var completenessBonus = (candidate.Genres.Count > 0 ? 6.0 : -8.0)
                                + (!string.IsNullOrWhiteSpace(candidate.Overview) ? 5.0 : -6.0)
                                + (candidate.TmdbId.HasValue ? 3.0 : 0.0)
                                + (candidate.IsLocalLibrary ? 2.5 : 0.0);

        var animeBonus = candidate.IsAnime && profile.AnimeAffinityRatio >= 0.35 ? 6.0 : 0.0;
        var episodeBonus = candidate.MediaType == "tv" && candidate.EpisodeCount.HasValue
            ? (candidate.EpisodeCount.Value >= Math.Max(10, minEpisodes) ? 3.0 : (candidate.EpisodeCount.Value < 4 ? -4.0 : 0.0))
            : 0.0;

        var recencyBonus = candidate.Year.HasValue && candidate.Year.Value >= 2018 ? 2.5 : (candidate.Year.HasValue && candidate.Year.Value >= 2010 ? 1.0 : 0.0);
        var dropPenalty = ComputeEarlyDropPenalty(candidate.Title, candidate.Genres, profile, enableEarlyDropPenalty);
        return (bayesian * 5.0) + (genreAffinity * 26.0) + completenessBonus + animeBonus + episodeBonus + recencyBonus + dropPenalty;
    }

    private static List<LocalMediaCandidate> BuildBalancedLocalPool(
        List<LocalMediaCandidate> ranked,
        bool hasExplicitQuotas,
        int targetMovies,
        int targetSeries,
        int maxPool)
    {
        if (!hasExplicitQuotas)
        {
            return ranked.Take(maxPool).ToList();
        }

        var movieShare = targetMovies > 0 ? Math.Max(10, (int)Math.Round(maxPool * ((double)targetMovies / Math.Max(1, targetMovies + targetSeries)))) : 0;
        var seriesShare = targetSeries > 0 ? Math.Max(10, maxPool - movieShare) : 0;

        var movies = ranked.Where(c => string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase)).Take(movieShare);
        var series = ranked.Where(c => !string.Equals(c.MediaType, "movie", StringComparison.OrdinalIgnoreCase)).Take(seriesShare);
        return movies.Concat(series).Take(maxPool).ToList();
    }

    private static RecommendationItem MapLocalCandidate(LocalMediaCandidate c, string reason, string metadataSource)
        => new()
        {
            Title = c.Title,
            Year = c.Year,
            MediaType = c.MediaType == "movie" ? "movie" : "series",
            EpisodeCount = c.EpisodeCount,
            Genres = c.Genres,
            Rating = c.CommunityRating,
            Reason = reason,
            TmdbId = c.TmdbId,
            IsAnime = c.IsAnime,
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
