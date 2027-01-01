using System;

namespace Jellyfin.Plugin.StreamHub.Models;

/// <summary>
/// Per-user recommendation preferences stored independently of global plugin defaults.
/// </summary>
public sealed class UserRecommendationPreferences
{
    /// <summary>
    /// Gets or sets the Jellyfin user identifier.
    /// </summary>
    public Guid UserId { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether series with more than <see cref="PreferredMinEpisodes"/>
    /// receive a moderate soft ranking boost without excluding shorter series.
    /// </summary>
    public bool PreferLongerSeries { get; set; }

    /// <summary>
    /// Gets or sets the episode threshold above which <see cref="PreferLongerSeries"/> applies its soft boost.
    /// </summary>
    public int PreferredMinEpisodes { get; set; } = 13;

    /// <summary>
    /// Gets or sets the UTC timestamp of the last update.
    /// </summary>
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Request payload for updating a user's recommendation preferences.
/// </summary>
public sealed class UpdateRecommendationPreferencesRequest
{
    /// <summary>
    /// Gets or sets the target Jellyfin user identifier.
    /// </summary>
    public Guid UserId { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether series with more than <see cref="PreferredMinEpisodes"/>
    /// receive a moderate soft ranking boost.
    /// </summary>
    public bool PreferLongerSeries { get; set; }

    /// <summary>
    /// Gets or sets the episode threshold (1-200).
    /// </summary>
    public int PreferredMinEpisodes { get; set; } = 13;
}
