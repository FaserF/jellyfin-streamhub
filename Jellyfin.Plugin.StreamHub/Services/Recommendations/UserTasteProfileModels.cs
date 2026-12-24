using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Extracted taste profile for a single Jellyfin user across selected and deduplication libraries.
/// </summary>
public sealed class UserTasteProfile
{
    /// <summary>Gets or sets the Jellyfin user ID.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the Jellyfin username.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Gets or sets the names of libraries analyzed.</summary>
    public List<string> AnalyzedLibraries { get; set; } = new();

    /// <summary>Gets or sets completed, favorited, rewatched, or deeply watched hits.</summary>
    public List<string> CompletedHits { get; set; } = new();

    /// <summary>Gets or sets titles currently being watched (partial progress, strong interest).</summary>
    public List<string> InProgressTitles { get; set; } = new();

    /// <summary>Gets or sets titles started and dropped early.</summary>
    public List<string> DroppedEarly { get; set; } = new();

    /// <summary>Gets or sets most recently played titles for recency-aware curation.</summary>
    public List<string> RecentActivity { get; set; } = new();

    /// <summary>Gets or sets all titles already owned or watched across Jellyfin, Emby, and Silo.</summary>
    public List<string> AllOwnedTitles { get; set; } = new();

    /// <summary>Gets or sets priority owned titles (popular/recent/same-genre) for LLM prompt exclusions.</summary>
    public List<string> PriorityOwnedExclusions { get; set; } = new();

    /// <summary>Gets or sets top watched/favorited TMDb seed items for Similar/Recommendation discovery.</summary>
    public List<(int TmdbId, string MediaType, string Title)> SeedTmdbItems { get; set; } = new();

    /// <summary>Gets or sets weighted genre preferences derived from engaged titles.</summary>
    public Dictionary<string, double> GenreWeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets the fraction (0.0-1.0) of engaged titles classified as anime.</summary>
    public double AnimeAffinityRatio { get; set; } = 0.5;

    /// <summary>Gets or sets the fraction (0.0-1.0) of engaged titles classified as series (vs. movies).</summary>
    public double SeriesAffinityRatio { get; set; } = 0.5;

    /// <summary>Gets or sets negative genre penalty weights derived from early-dropped titles.</summary>
    public Dictionary<string, double> EarlyDropGenrePenalties { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets normalized franchise keys for titles dropped early.</summary>
    public HashSet<string> DroppedFranchiseKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets the median release year of engaged titles.</summary>
    public int? MedianPreferredYear { get; set; }

    /// <summary>Gets or sets the IDs of series where at least one episode has been played.</summary>
    public HashSet<Guid> StartedSeriesIds { get; set; } = new();

    /// <summary>Gets or sets cached episode counts per series ID computed during profile analysis.</summary>
    public Dictionary<Guid, int> SeriesEpisodeCounts { get; set; } = new();
}

/// <summary>
/// Represents an unwatched/unstarted local Jellyfin item eligible for local-only recommendations.
/// </summary>
public sealed class LocalMediaCandidate
{
    /// <summary>Gets or sets the Jellyfin item ID.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets the item title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the release year.</summary>
    public int? Year { get; set; }

    /// <summary>Gets or sets the media type ("movie" or "tv").</summary>
    public string MediaType { get; set; } = "movie";

    /// <summary>Gets or sets the library display name.</summary>
    public string LibraryName { get; set; } = string.Empty;

    /// <summary>Gets or sets the genres.</summary>
    public List<string> Genres { get; set; } = new();

    /// <summary>Gets or sets the community rating.</summary>
    public double? CommunityRating { get; set; }

    /// <summary>Gets or sets the overview/synopsis.</summary>
    public string Overview { get; set; } = string.Empty;

    /// <summary>Gets or sets the TMDb ID if available.</summary>
    public int? TmdbId { get; set; }

    /// <summary>Gets or sets the total episode count for series.</summary>
    public int? EpisodeCount { get; set; }

    /// <summary>Gets or sets a value indicating whether the item appears to be anime.</summary>
    public bool IsAnime { get; set; }

    /// <summary>Gets or sets a value indicating whether the item lives in a local (non-federated) library.</summary>
    public bool IsLocalLibrary { get; set; }
}
