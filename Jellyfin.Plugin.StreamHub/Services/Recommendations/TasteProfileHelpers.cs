using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Pure helper functions for genre mapping, noise/junk rejection, anime detection,
/// Bayesian rating shrinkage, and taste-affinity scoring.
/// </summary>
public static class TasteProfileHelpers
{
    private static readonly Regex NumericOnlyTitleRegex = new(@"^\d{3,}$", RegexOptions.Compiled);
    private static readonly Regex BracketsMetadataRegex = new(@"\s*\[(tmdbid|tvdbid|imdbid|embymovie|embyseries)-[^\]]+\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Genres that pollute movie/series recommendations unless explicitly requested in the mood prompt.
    /// </summary>
    public static readonly HashSet<string> DefaultNoiseGenres = new(StringComparer.OrdinalIgnoreCase)
    {
        "News",
        "Talk",
        "Reality",
        "Soap",
        "Kids",
        "Variety",
        "Game Show",
        "Documentary"
    };

    /// <summary>
    /// Maps all standard TMDb movie and TV genre IDs to canonical English genre names.
    /// </summary>
    public static List<string> MapTmdbGenreIds(IReadOnlyList<int>? genreIds)
    {
        if (genreIds == null || genreIds.Count == 0)
        {
            return new List<string>();
        }

        var list = new List<string>(genreIds.Count);
        foreach (var id in genreIds)
        {
            var name = id switch
            {
                28 => "Action",
                12 => "Adventure",
                16 => "Animation",
                35 => "Comedy",
                80 => "Crime",
                99 => "Documentary",
                18 => "Drama",
                10751 => "Family",
                14 => "Fantasy",
                36 => "History",
                27 => "Horror",
                10402 => "Music",
                9648 => "Mystery",
                10749 => "Romance",
                878 => "Science Fiction",
                10770 => "TV Movie",
                53 => "Thriller",
                10752 => "War",
                37 => "Western",
                10759 => "Action & Adventure",
                10762 => "Kids",
                10763 => "News",
                10764 => "Reality",
                10765 => "Sci-Fi & Fantasy",
                10766 => "Soap",
                10767 => "Talk",
                10768 => "War & Politics",
                _ => null
            };
            if (name != null && !list.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(name);
            }
        }

        return list;
    }

    /// <summary>
    /// Normalizes genre labels (including German Jellyfin variants like "Krimi" or combined TMDb TV labels)
    /// into canonical tokens for overlap scoring.
    /// </summary>
    public static IEnumerable<string> ExpandCanonicalGenres(IEnumerable<string>? genres)
    {
        if (genres == null)
        {
            yield break;
        }

        foreach (var raw in genres)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var g = raw.Trim();
            if (g.Equals("Krimi", StringComparison.OrdinalIgnoreCase))
            {
                yield return "Crime";
            }
            else if (g.Equals("Sci-Fi", StringComparison.OrdinalIgnoreCase))
            {
                yield return "Science Fiction";
            }
            else if (g.Equals("Sci-Fi & Fantasy", StringComparison.OrdinalIgnoreCase))
            {
                yield return "Science Fiction";
                yield return "Fantasy";
            }
            else if (g.Equals("Action & Adventure", StringComparison.OrdinalIgnoreCase))
            {
                yield return "Action";
                yield return "Adventure";
            }
            else if (g.Equals("War & Politics", StringComparison.OrdinalIgnoreCase))
            {
                yield return "War";
                yield return "Drama";
            }
            else
            {
                yield return g;
            }
        }
    }

    /// <summary>
    /// Strips inline provider tags like <c>[tmdbid-123]</c> from library titles.
    /// </summary>
    public static string CleanDisplayTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        return BracketsMetadataRegex.Replace(title, string.Empty).Trim();
    }

    /// <summary>
    /// Returns true if a title looks like long numeric or trivially corrupt metadata (e.g. "128" or "1313"),
    /// while preserving iconic two-digit shows like "24" or "86".
    /// </summary>
    public static bool IsJunkTitle(string? title)
    {
        var cleaned = CleanDisplayTitle(title);
        if (cleaned.Length < 2)
        {
            return true;
        }

        return NumericOnlyTitleRegex.IsMatch(cleaned);
    }

    /// <summary>
    /// Returns true when a title belongs to a noise genre that was NOT explicitly requested in <paramref name="moodPrompt"/>.
    /// </summary>
    public static bool HasUnrequestedNoiseGenre(IReadOnlyCollection<string>? genres, string? moodPrompt)
    {
        if (genres == null || genres.Count == 0)
        {
            return false;
        }

        var prompt = moodPrompt ?? string.Empty;
        foreach (var raw in genres)
        {
            if (string.IsNullOrWhiteSpace(raw) || !DefaultNoiseGenres.Contains(raw.Trim()))
            {
                continue;
            }

            if (MoodExplicitlyRequestsGenre(prompt, raw.Trim()))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool MoodExplicitlyRequestsGenre(string prompt, string genre)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return false;
        }

        if (prompt.Contains(genre, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return genre.ToLowerInvariant() switch
        {
            "documentary" => prompt.Contains("doku", StringComparison.OrdinalIgnoreCase) || prompt.Contains("docu", StringComparison.OrdinalIgnoreCase),
            "kids" => prompt.Contains("kinder", StringComparison.OrdinalIgnoreCase) || prompt.Contains("child", StringComparison.OrdinalIgnoreCase),
            "news" => prompt.Contains("nachricht", StringComparison.OrdinalIgnoreCase) || prompt.Contains("satir", StringComparison.OrdinalIgnoreCase),
            "reality" => prompt.Contains("game show", StringComparison.OrdinalIgnoreCase),
            "game show" => prompt.Contains("quiz", StringComparison.OrdinalIgnoreCase) || prompt.Contains("show", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    /// <summary>
    /// Computes a heuristic anime classification from genres, language, path, and metadata source.
    /// </summary>
    public static bool IsLikelyAnime(IEnumerable<string>? genres, string? originalLanguage, string? path, string? source)
    {
        if (string.Equals(source, "jikan", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(source, "consumet", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(path) &&
            path.Contains("anime", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var genreList = genres?.ToList() ?? new List<string>();
        if (genreList.Any(g => g.Equals("Anime", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return string.Equals(originalLanguage, "ja", StringComparison.OrdinalIgnoreCase) &&
               genreList.Any(g => g.Equals("Animation", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Computes a Bayesian-smoothed rating so low-vote 10.0 flukes do not beat widely acclaimed titles.
    /// </summary>
    public static double BayesianRating(double? rating, int? voteCount, double priorMean = 6.9, double confidenceVotes = 250.0)
    {
        if (!rating.HasValue || rating.Value <= 0)
        {
            return priorMean - 0.8;
        }

        if (!voteCount.HasValue || voteCount.Value <= 0)
        {
            // Unverified local ratings (often single-vote 10.0 imports) get stronger shrinkage toward prior.
            const double unknownVoteWeight = 0.25;
            return (rating.Value * unknownVoteWeight) + (priorMean * (1.0 - unknownVoteWeight));
        }

        var v = Math.Max(0, voteCount.Value);
        return ((v / (v + confidenceVotes)) * rating.Value) + ((confidenceVotes / (v + confidenceVotes)) * priorMean);
    }

    /// <summary>
    /// Computes a normalized genre-affinity score in [0.0, 1.0] against the user's weighted genre map.
    /// </summary>
    public static double ComputeGenreAffinity(IEnumerable<string>? candidateGenres, IReadOnlyDictionary<string, double> genreWeights)
    {
        if (candidateGenres == null || genreWeights.Count == 0)
        {
            return 0.0;
        }

        var canonical = ExpandCanonicalGenres(candidateGenres)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (canonical.Count == 0)
        {
            return 0.0;
        }

        var maxWeight = genreWeights.Values.DefaultIfEmpty(1.0).Max();
        if (maxWeight <= 0)
        {
            return 0.0;
        }

        var matched = 0.0;
        foreach (var g in canonical)
        {
            if (genreWeights.TryGetValue(g, out var w))
            {
                matched += w / maxWeight;
            }
        }

        // Diminishing returns after ~3 strong genre matches so broad multi-genre tags do not dominate.
        return Math.Min(1.0, matched / 2.2);
    }
}
