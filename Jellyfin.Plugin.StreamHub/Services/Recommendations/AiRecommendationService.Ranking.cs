using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Recommendations;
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
            TopGenres = profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key).ToList(),
            MedianPreferredYear = profile.MedianPreferredYear,
            P25Year = profile.P25Year,
            P75Year = profile.P75Year,
            LibraryShares = new Dictionary<string, double>(profile.LibraryShares, StringComparer.OrdinalIgnoreCase),
            CatchUpCount = profile.CatchUpNewEpisodes.Count
        };

    private static HashSet<string> BuildExclusionSet(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        PluginConfiguration config,
        bool excludeInProgress = true)
    {
        var excludedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var titleSources = profile.AllOwnedTitles.Concat(dismissed.Select(d => d.Title));
        if (excludeInProgress)
        {
            titleSources = titleSources.Concat(profile.InProgressTitles.Select(StripBracketSuffix));
        }

        foreach (var raw in titleSources)
        {
            AddExclusionKeys(excludedSet, raw);
        }

        foreach (var key in profile.OwnedTitleKeys.Concat(profile.RatedExclusionKeys))
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                excludedSet.Add(key);
            }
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
            foreach (var excludedToken in Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows))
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
    /// Computes a composite taste score for an unwatched local item using <see cref="TasteScorer"/> from <c>FaserF.Jellyfin.Common</c>.
    /// </summary>
    public static double ScoreLocalCandidate(
        LocalMediaCandidate candidate,
        UserTasteProfile profile,
        int minEpisodes,
        bool enableEarlyDropPenalty = true)
    {
        var hasMetadata = candidate.Genres.Count > 0 && !string.IsNullOrWhiteSpace(candidate.Overview);
        var effectiveVotes = hasMetadata && candidate.TmdbId.HasValue ? 200 : (candidate.Genres.Count > 0 ? 40 : 0);
        var specCandidate = new RecommendationCandidate
        {
            Title = candidate.Title,
            MediaType = string.Equals(candidate.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series",
            Rating = candidate.CommunityRating,
            VoteCount = effectiveVotes,
            Genres = candidate.Genres,
            Tags = candidate.Tags,
            OriginalLanguage = candidate.OriginalLanguage,
            HasOverview = !string.IsNullOrWhiteSpace(candidate.Overview),
            TmdbId = candidate.TmdbId,
            IsLocalLibrary = candidate.IsLocalLibrary,
            IsAnime = candidate.IsAnime,
            EpisodeCount = candidate.EpisodeCount,
            EpisodeRuntimeMin = candidate.EpisodeRuntimeMin,
            Year = candidate.Year,
            LibraryId = candidate.LibraryId,
            LibraryName = candidate.LibraryName
        };

        var cfg = new RecommendationProfileConfig
        {
            MinEpisodes = Math.Max(1, minEpisodes),
            EarlyDropPenalty = enableEarlyDropPenalty
        };

        return TasteScorer.Score(specCandidate, profile.ToTasteSummary(), cfg).Score;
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
            ItemId = c.ItemId != Guid.Empty ? c.ItemId : null,
            Title = c.Title,
            Year = c.Year,
            MediaType = c.MediaType == "movie" ? "movie" : "series",
            EpisodeCount = c.EpisodeCount,
            RuntimeMinutes = c.EpisodeRuntimeMin,
            EpisodeRuntimeMinutes = c.MediaType == "movie" ? null : c.EpisodeRuntimeMin,
            PosterUrl = c.ItemId != Guid.Empty ? $"/Items/{c.ItemId:N}/Images/Primary?maxWidth=300&quality=90" : null,
            Genres = c.Genres,
            Rating = c.CommunityRating,
            VoteCount = c.VoteCount > 0 ? c.VoteCount : null,
            OriginalLanguage = c.OriginalLanguage,
            Reason = reason,
            TmdbId = c.TmdbId,
            IsAnime = c.IsAnime,
            LibraryName = c.LibraryName,
            IsLocalLibrary = c.IsLocalLibrary,
            ResolvableViaStreamHub = true,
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
            if (string.Equals(best.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(best.Id, out var resolvedTmdbId) && resolvedTmdbId > 0)
            {
                var details = await _seerrBridge.FetchMediaDetailsAsync(resolvedTmdbId, best.MediaType, config, cancellationToken).ConfigureAwait(false);
                if (details != null)
                {
                    item.RuntimeMinutes = details.RuntimeMinutes ?? item.RuntimeMinutes;
                    item.EpisodeRuntimeMinutes = item.MediaType == "movie" ? null : (details.RuntimeMinutes ?? item.EpisodeRuntimeMinutes);
                    item.EpisodeCount = details.NumberOfEpisodes ?? item.EpisodeCount;
                    item.Rating = details.Rating ?? item.Rating;
                    item.VoteCount = details.VoteCount ?? item.VoteCount;
                    item.OriginalLanguage = details.OriginalLanguage ?? item.OriginalLanguage;
                    item.PosterUrl = details.PosterUrl ?? item.PosterUrl;
                    item.StreamingProviders = details.StreamingProviders.ToList();
                }
            }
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
