using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Seerr-compatible media availability status codes.
/// </summary>
public static class SeerrMediaStatus
{
    public const int Unknown = 1;
    public const int Pending = 2;
    public const int Processing = 3;
    public const int PartiallyAvailable = 4;
    public const int Available = 5;

    public static string ToLabel(int status) => status switch
    {
        Available => "AVAILABLE",
        PartiallyAvailable => "PARTIALLY_AVAILABLE",
        Processing => "PROCESSING",
        Pending => "PENDING",
        _ => "UNKNOWN",
    };
}

/// <summary>
/// Single source match returned by <see cref="UnifiedAvailabilityService"/>.
/// </summary>
public sealed record SourceAvailabilityMatch(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("matchedId")] string? MatchedId,
    [property: JsonPropertyName("mediaType")] string MediaType,
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("qualities")] IReadOnlyList<string> Qualities,
    [property: JsonPropertyName("audioLanguages")] IReadOnlyList<string> AudioLanguages,
    [property: JsonPropertyName("subtitleLanguages")] IReadOnlyList<string> SubtitleLanguages,
    [property: JsonPropertyName("hasDub")] bool HasDub,
    [property: JsonPropertyName("hasSub")] bool HasSub,
    [property: JsonPropertyName("episodeCount")] int? EpisodeCount,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("url")] string? Url = null,
    [property: JsonPropertyName("notes")] string? Notes = null);

/// <summary>
/// Seerr-style unified availability report aggregating all configured sources.
/// </summary>
public sealed record UnifiedAvailabilityReport(
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("mediaType")] string MediaType,
    [property: JsonPropertyName("tmdbId")] string? TmdbId,
    [property: JsonPropertyName("tvdbId")] string? TvdbId,
    [property: JsonPropertyName("imdbId")] string? ImdbId,
    [property: JsonPropertyName("mediaStatus")] int MediaStatus,
    [property: JsonPropertyName("mediaStatusLabel")] string MediaStatusLabel,
    [property: JsonPropertyName("seerrSynced")] bool SeerrSynced,
    [property: JsonPropertyName("bestQuality")] string? BestQuality,
    [property: JsonPropertyName("hasEnglishDub")] bool HasEnglishDub,
    [property: JsonPropertyName("hasGermanDub")] bool HasGermanDub,
    [property: JsonPropertyName("hasSub")] bool HasSub,
    [property: JsonPropertyName("availableQualities")] IReadOnlyList<string> AvailableQualities,
    [property: JsonPropertyName("availableAudioLanguages")] IReadOnlyList<string> AvailableAudioLanguages,
    [property: JsonPropertyName("sourcesChecked")] IReadOnlyList<string> SourcesChecked,
    [property: JsonPropertyName("sources")] IReadOnlyList<SourceAvailabilityMatch> Sources,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings,
    [property: JsonPropertyName("checkedAtUtc")] DateTime CheckedAtUtc);
