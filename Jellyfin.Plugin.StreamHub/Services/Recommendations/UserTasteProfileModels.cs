using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Stratified TMDb seed entry derived from the user's full watch history.
/// </summary>
public sealed record TasteSeedEntry(
    int TmdbId,
    string MediaType,
    string Title,
    bool IsAnime,
    double Score,
    DateTime? LastPlayed,
    IReadOnlyList<string> Genres,
    string Slot);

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

    /// <summary>Gets or sets stratified whole-history TMDb seeds (top, recent, genre-diverse).</summary>
    public List<TasteSeedEntry> DiverseSeeds { get; set; } = new();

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

    /// <summary>Gets or sets the P25 release year quantile for smooth era scoring.</summary>
    public double? P25Year { get; set; }

    /// <summary>Gets or sets the P75 release year quantile for smooth era scoring.</summary>
    public double? P75Year { get; set; }

    /// <summary>Gets or sets whether enough samples exist for the v2 smooth era affinity curve.</summary>
    public bool HasEraCurve { get; set; }

    /// <summary>Gets or sets the median episode count across engaged series.</summary>
    public double? MedianEpisodes { get; set; }

    /// <summary>Gets or sets the median episode count across engaged anime series.</summary>
    public double? AnimeMedianEpisodes { get; set; }

    /// <summary>Gets or sets the median episode count across engaged live-action series.</summary>
    public double? LiveMedianEpisodes { get; set; }

    /// <summary>Gets or sets whether enough samples exist for the v2 smooth episode-length curve.</summary>
    public bool HasLengthCurve { get; set; }

    /// <summary>Gets or sets soft-proportional effective shares per library name/ID.</summary>
    public Dictionary<string, double> LibraryShares { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets library weighting modes (Primary, DedupOnly, Excluded).</summary>
    public Dictionary<string, LibraryWeightMode> LibraryModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets previously engaged series with new unplayed regular episodes (Season &gt; 0).</summary>
    public List<CatchUpEpisodeItem> CatchUpNewEpisodes { get; set; } = new();

    /// <summary>Gets or sets the user's most recent Jellyfin playback timestamp.</summary>
    public DateTimeOffset? LastPlaybackUtc { get; set; }

    /// <summary>Gets or sets the total count of watched movies/episodes for delta detection.</summary>
    public int WatchedItemsCount { get; set; }

    /// <summary>Gets or sets a deterministic SHA-256 hash summarizing this taste profile state.</summary>
    public string ProfileContentHash { get; set; } = string.Empty;

    /// <summary>Gets or sets all normalized title keys already owned or watched across ALL Jellyfin/Emby/Silo libraries (no cap).</summary>
    public HashSet<string> OwnedTitleKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets all normalized franchise keys already owned or watched across ALL libraries.</summary>
    public HashSet<string> OwnedFranchiseKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets all TMDb keys (<c>tmdb:movie:123</c> / <c>tmdb:tv:456</c>) already owned or watched.</summary>
    public HashSet<string> OwnedTmdbKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets exclusion keys (title/franchise/tmdb) of explicitly rated items so they never leak into discovery.</summary>
    public HashSet<string> RatedExclusionKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets explicit ratings (0-10 scale; 0-10 store takes precedence over 1-5 stars).</summary>
    public Dictionary<string, double> ExplicitRatingsByKey { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets inferred preferred language shares (e.g. de/en/ja) from watch history.</summary>
    public Dictionary<string, double> PreferredLanguages { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets count of watched items carrying language metadata.</summary>
    public int LanguageTaggedWatchCount { get; set; }

    /// <summary>Gets or sets favorite actors/directors extracted from engaged hits.</summary>
    public HashSet<string> FavoritePeople { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets the IDs of series where at least one episode has been played.</summary>
    public HashSet<Guid> StartedSeriesIds { get; set; } = new();

    /// <summary>Gets or sets cached regular (non-S00) episode counts per series ID computed during profile analysis.</summary>
    public Dictionary<Guid, int> SeriesEpisodeCounts { get; set; } = new();

    /// <summary>Projects this profile into the shared <see cref="UserTasteSummary"/> record for Spec v2.0 scoring.</summary>
    public UserTasteSummary ToTasteSummary() => new()
    {
        GenreWeights = new Dictionary<string, double>(GenreWeights, StringComparer.OrdinalIgnoreCase),
        AnimeAffinityRatio = AnimeAffinityRatio,
        SeriesAffinityRatio = SeriesAffinityRatio,
        ResolvedSeriesRatioPct = double.IsFinite(SeriesAffinityRatio)
            ? (int)Math.Round(Math.Clamp(SeriesAffinityRatio, 0.0, 1.0) * 100.0)
            : 50,
        ResolvedAnimeRatioPct = double.IsFinite(AnimeAffinityRatio)
            ? (int)Math.Round(Math.Clamp(AnimeAffinityRatio, 0.0, 1.0) * 100.0)
            : 0,
        EarlyDropGenrePenalties = new Dictionary<string, double>(EarlyDropGenrePenalties, StringComparer.OrdinalIgnoreCase),
        DroppedFranchiseKeys = new HashSet<string>(DroppedFranchiseKeys, StringComparer.OrdinalIgnoreCase),
        DroppedEarlyTitles = DroppedEarly.ToList(),
        InProgressKeys = InProgressTitles
            .Select(t => RecommendationGenreHelpers.NormalizeTitleKey(t))
            .Where(k => k.Length > 0)
            .ToHashSet(StringComparer.Ordinal),
        WatchedKeys = AllOwnedTitles
            .Select(t => RecommendationGenreHelpers.NormalizeTitleKey(t))
            .Where(k => k.Length > 0)
            .ToHashSet(StringComparer.Ordinal),
        MedianPreferredYear = MedianPreferredYear,
        P25Year = P25Year,
        P75Year = P75Year,
        HasEraCurve = HasEraCurve,
        MedianEpisodes = MedianEpisodes,
        AnimeMedianEpisodes = AnimeMedianEpisodes,
        LiveMedianEpisodes = LiveMedianEpisodes,
        HasLengthCurve = HasLengthCurve,
        LibraryShares = new Dictionary<string, double>(LibraryShares, StringComparer.OrdinalIgnoreCase),
        LibraryModes = new Dictionary<string, LibraryWeightMode>(LibraryModes, StringComparer.OrdinalIgnoreCase),
        ExplicitRatings = new Dictionary<string, double>(ExplicitRatingsByKey, StringComparer.OrdinalIgnoreCase),
        PreferredLanguages = new Dictionary<string, double>(PreferredLanguages, StringComparer.OrdinalIgnoreCase),
        LanguageTaggedWatchCount = LanguageTaggedWatchCount,
        FavoritePeople = new HashSet<string>(FavoritePeople, StringComparer.OrdinalIgnoreCase)
    };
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

    /// <summary>Gets or sets the library ID.</summary>
    public string? LibraryId { get; set; }

    /// <summary>Gets or sets the library display name.</summary>
    public string LibraryName { get; set; } = string.Empty;

    /// <summary>Gets or sets the genres.</summary>
    public List<string> Genres { get; set; } = new();

    /// <summary>Gets or sets the item tags.</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>Gets or sets the ISO original language if known.</summary>
    public string? OriginalLanguage { get; set; }

    /// <summary>Gets or sets the community rating.</summary>
    public double? CommunityRating { get; set; }

    /// <summary>Gets or sets the overview/synopsis.</summary>
    public string Overview { get; set; } = string.Empty;

    /// <summary>Gets or sets the TMDb ID if available.</summary>
    public int? TmdbId { get; set; }

    /// <summary>Gets or sets the total regular episode count for series.</summary>
    public int? EpisodeCount { get; set; }

    /// <summary>Gets or sets the average episode runtime in minutes.</summary>
    public int? EpisodeRuntimeMin { get; set; }

    /// <summary>Gets or sets a value indicating whether the item appears to be anime.</summary>
    public bool IsAnime { get; set; }

    /// <summary>Gets or sets a value indicating whether the item lives in a local (non-federated) library.</summary>
    public bool IsLocalLibrary { get; set; }

    /// <summary>Gets or sets people (actors/directors) associated with this local item.</summary>
    public List<string> People { get; set; } = new();

    /// <summary>Gets or sets the community vote count if known.</summary>
    public int VoteCount { get; set; }
}
