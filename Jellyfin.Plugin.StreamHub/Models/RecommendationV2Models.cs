using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.StreamHub.Models;

/// <summary>
/// A previously watched, completed, or favorited series/anime that has unplayed new regular episodes (Season &gt; 0).
/// </summary>
public sealed class CatchUpEpisodeItem
{
    public Guid SeriesId { get; set; }

    public string SeriesTitle { get; set; } = string.Empty;

    public Guid? NextEpisodeId { get; set; }

    public string NextEpisodeLabel { get; set; } = string.Empty;

    public string NextEpisodeTitle { get; set; } = string.Empty;

    public int? RuntimeMinutes { get; set; }

    public int NewEpisodeCount { get; set; }

    public int WindowDays { get; set; } = 30;

    public string LibraryName { get; set; } = string.Empty;

    public int? Year { get; set; }

    public List<string> Genres { get; set; } = new();

    public double? Rating { get; set; }

    public string? PosterUrl { get; set; }

    public int? TmdbId { get; set; }

    public bool IsAnime { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string? MediaUrl { get; set; }

    public int? LatestSeason { get; set; }

    public int? LatestEpisode { get; set; }

    public DateTimeOffset? LatestAddedUtc { get; set; }

    public DateTimeOffset? LatestEpisodeUtc { get; set; }
}

/// <summary>
/// Descriptor for a 0-token Evening Quick-Picker preset.
/// </summary>
public sealed class EveningPresetDescriptor
{
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public List<string> MediaTypes { get; set; } = new();

    public bool AnimeOnly { get; set; }

    public int? MaxEpisodeRuntimeMin { get; set; }

    public int? MinEpisodeCount { get; set; }

    public double? MinBayesianRating { get; set; }

    public int MatchCount { get; set; }
}

/// <summary>
/// Request payload for the unified 3-bucket Evening Feed endpoint.
/// </summary>
public sealed class EveningFeedRequest
{
    public Guid UserId { get; set; }

    public string Preset { get; set; } = "all";

    public int Count { get; set; } = 12;

    public bool IncludeCatchUpNewEpisodes { get; set; } = true;

    public bool UseCache { get; set; } = true;

    public bool ForceRefresh { get; set; }

    public string Surface { get; set; } = "launcher_home";

    public string? MoodPrompt { get; set; }

    public string MediaType { get; set; } = "mix_all";

    public double? MinRating { get; set; }

    public int? MinVoteCount { get; set; }

    public int? MinYear { get; set; }

    public int? MaxYear { get; set; }

    public int MinEpisodes { get; set; } = 6;

    public string AudioPreference { get; set; } = "en_dub";

    public int? SeriesRatioPct { get; set; }

    public int? AnimeRatioPct { get; set; }

    public string? ExcludedTags { get; set; }

    public string? ExcludedGenres { get; set; }

    public string? ExcludedLanguages { get; set; }

    public bool? ExcludeInProgress { get; set; }

    public bool? EnableEarlyDropPenalty { get; set; }

    public List<Guid>? LibraryIds { get; set; }

    public List<string>? LibraryNames { get; set; }

    public List<Guid>? LocalLibraryIds { get; set; }

    public List<string>? LocalLibraryNames { get; set; }

    public string? Language { get; set; }
}

/// <summary>
/// Structured 3-section weekly personalized digest shared by Newsletter HTML and JSON API.
/// </summary>
public sealed class WeeklyDigestResponse
{
    public Guid UserId { get; set; }

    public string Username { get; set; } = string.Empty;

    public string Language { get; set; } = "en";

    public DateTimeOffset PeriodStartUtc { get; set; }

    public DateTimeOffset PeriodEndUtc { get; set; }

    public DateTimeOffset GeneratedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool CacheHit { get; set; }

    public string ActivityTier { get; set; } = "Active";

    public List<CatchUpEpisodeItem> NewEpisodesForYou { get; set; } = new();

    public List<RecommendationItem> NewInJellyfinForYou { get; set; } = new();

    public List<RecommendationItem> WeekendGemsAndSeerr { get; set; } = new();

    public RecommendationTasteSummary? TasteSummary { get; set; }
}

/// <summary>
/// Unified 3-bucket Evening Feed response returned to Launcher, Quick Picker, and StreamHub UI.
/// </summary>
public sealed class EveningFeedResponse
{
    public Guid UserId { get; set; }

    public string Username { get; set; } = string.Empty;

    public string ActivePreset { get; set; } = "all";

    public List<string> AnalyzedLibraries { get; set; } = new();

    public List<CatchUpEpisodeItem> CatchUpNewEpisodes { get; set; } = new();

    public List<RecommendationItem> LocalLibraryPicks { get; set; } = new();

    public List<RecommendationItem> SeerrDiscoveryPicks { get; set; } = new();

    public List<EveningPresetDescriptor> EveningPresets { get; set; } = new();

    public RecommendationTasteSummary? TasteSummary { get; set; }

    public WeeklyDigestResponse? WeeklyDigest { get; set; }

    public string ActivityTier { get; set; } = "Active";

    public bool CacheHit { get; set; }

    public DateTimeOffset GeneratedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? NextEligibleRefreshUtc { get; set; }

    public string ModelUsed { get; set; } = string.Empty;
}

/// <summary>
/// Cached mood-prompt recommendation result keyed by SHA-256 hash.
/// </summary>
public sealed class CachedMoodEntry
{
    public string MoodHash { get; set; } = string.Empty;

    public DateTimeOffset GeneratedAtUtc { get; set; }

    public RecommendationResponse Response { get; set; } = new();
}

/// <summary>
/// Persistent per-user recommendation cache &amp; feature-usage telemetry entry.
/// </summary>
public sealed class UserRecommendationCacheEntry
{
    public Guid UserId { get; set; }

    public string Username { get; set; } = string.Empty;

    public string ProfileContentHash { get; set; } = string.Empty;

    public int WatchedItemsCount { get; set; }

    public int DismissalsCount { get; set; }

    public DateTimeOffset? GeneratedAtUtc { get; set; }

    public DateTimeOffset? NextEligibleRefreshUtc { get; set; }

    public DateTimeOffset? LastForceRefreshUtc { get; set; }

    public DateTimeOffset? LastAiCallUtc { get; set; }

    public string ActivityTier { get; set; } = "Active";

    public string LastDecision { get; set; } = string.Empty;

    public string LastDecisionReason { get; set; } = string.Empty;

    public Dictionary<string, DateTimeOffset> LastAccessedBySurfaceUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public EveningFeedResponse? CachedEveningFeed { get; set; }

    public RecommendationResponse? CachedGenerateResponse { get; set; }

    public WeeklyDigestResponse? CachedWeeklyDigest { get; set; }

    public Dictionary<string, CachedMoodEntry> MoodCache { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Admin diagnostic summary for a single user's recommendation cache state.
/// </summary>
public sealed class RecommendationCacheStatusEntry
{
    public Guid UserId { get; set; }

    public string Username { get; set; } = string.Empty;

    public bool HasCache { get; set; }

    public string ActivityTier { get; set; } = string.Empty;

    public string LastDecision { get; set; } = string.Empty;

    public string LastDecisionReason { get; set; } = string.Empty;

    public DateTimeOffset? GeneratedAtUtc { get; set; }

    public DateTimeOffset? NextEligibleRefreshUtc { get; set; }

    public DateTimeOffset? LastAnyFeatureAccessUtc { get; set; }

    public Dictionary<string, DateTimeOffset> LastAccessedBySurfaceUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int WatchedItemsCount { get; set; }

    public int DismissalsCount { get; set; }

    public int MoodCacheEntries { get; set; }

    public int LocalPickCount { get; set; }

    public int SeerrPickCount { get; set; }

    public int CatchUpCount { get; set; }
}

/// <summary>
/// Admin diagnostic response for GET /StreamHub/Recommendations/CacheStatus.
/// </summary>
public sealed class RecommendationCacheStatusResponse
{
    public int TotalUsersCached { get; set; }

    public DateTimeOffset CheckedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public List<RecommendationCacheStatusEntry> Users { get; set; } = new();
}
