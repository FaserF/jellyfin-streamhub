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
    private static List<RecommendationItem> SelectWithQuotas(
        List<RecommendationItem> candidates,
        RecommendationRequest request,
        int targetMovies,
        int targetSeries,
        int totalCount)
    {
        if (!request.MovieCount.HasValue && !request.SeriesCount.HasValue)
        {
            return candidates.Take(totalCount).ToList();
        }

        var selected = new List<RecommendationItem>();
        var moviesAdded = 0;
        var seriesAdded = 0;
        foreach (var item in candidates)
        {
            if (selected.Count >= totalCount)
            {
                break;
            }

            var isMovie = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
            if (isMovie && moviesAdded < targetMovies)
            {
                selected.Add(item);
                moviesAdded++;
            }
            else if (!isMovie && seriesAdded < targetSeries)
            {
                selected.Add(item);
                seriesAdded++;
            }
        }

        return selected;
    }

    /// <summary>
    /// Normalizes a title for fuzzy owned/dismissed matching (strips trailing year and punctuation).
    /// </summary>
    internal static List<string> MapTmdbGenreIds(IReadOnlyList<int>? genreIds)
    {
        if (genreIds == null || genreIds.Count == 0)
        {
            return new List<string>();
        }

        var list = new List<string>();
        foreach (var id in genreIds)
        {
            var name = id switch
            {
                16 => "Animation",
                10751 => "Family",
                10762 => "Kids",
                10763 => "News",
                10764 => "Reality",
                10766 => "Soap",
                10767 => "Talk",
                _ => null
            };
            if (name != null)
            {
                list.Add(name);
            }
        }

        return list;
    }

    public static string NormalizeTitleKey(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var noYear = System.Text.RegularExpressions.Regex.Replace(title, @"\(\d{4}\)", string.Empty);
        var alnum = System.Text.RegularExpressions.Regex.Replace(noYear.ToLowerInvariant(), @"[^a-z0-9]+", " ");
        return alnum.Trim();
    }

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
        if (!string.IsNullOrEmpty(baseKey) && baseKey.Length >= 4)
        {
            excludedSet.Add(baseKey);
        }
    }

    private static string StripFranchiseSuffix(string title)
    {
        var cleaned = System.Text.RegularExpressions.Regex.Replace(title, @"\s*\(\d{4}\)\s*$", string.Empty).Trim();
        var colonIdx = cleaned.IndexOf(':');
        if (colonIdx > 2)
        {
            cleaned = cleaned[..colonIdx].Trim();
        }

        return System.Text.RegularExpressions.Regex.Replace(
            cleaned,
            @"\s+(Kai|One Pace|Season\s*\d+|Part\s*\d+|Movie\s*\d*)$",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
    }

    internal static bool IsTitleExcluded(string title, HashSet<string> excludedNormalized)
    {
        var key = NormalizeTitleKey(title);
        if (string.IsNullOrEmpty(key) || excludedNormalized.Contains(key))
        {
            return true;
        }

        var baseKey = NormalizeTitleKey(StripFranchiseSuffix(title));
        return !string.IsNullOrEmpty(baseKey) && excludedNormalized.Contains(baseKey);
    }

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
            var best = matches.FirstOrDefault(m => string.Equals(m.Title, item.Title, StringComparison.OrdinalIgnoreCase))
                ?? matches.FirstOrDefault();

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

            item.IsAnime = (best.GenreIds != null && best.GenreIds.Contains(16)) ||
                           string.Equals(best.Source, "jikan", StringComparison.OrdinalIgnoreCase) ||
                           item.Genres.Any(g => g.Contains("anime", StringComparison.OrdinalIgnoreCase));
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
