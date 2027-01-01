using System;
using Jellyfin.Plugin.StreamHub.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public partial class RecommendationsController
{
    /// <summary>
    /// Returns per-user recommendation preferences (e.g. opt-in soft boost for &gt;13 episode series).
    /// </summary>
    [HttpGet("Preferences")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<UserRecommendationPreferences> GetPreferences([FromQuery] Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return BadRequest(new { error = "userId is required." });
        }

        if (!CanAccessUser(userId))
        {
            return Forbid();
        }

        var prefs = _preferencesStore?.GetPreferences(userId)
            ?? new UserRecommendationPreferences { UserId = userId };
        return Ok(prefs);
    }

    /// <summary>
    /// Updates per-user recommendation preferences and invalidates the user's warm recommendation cache.
    /// </summary>
    [HttpPut("Preferences")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<UserRecommendationPreferences> UpdatePreferences([FromBody] UpdateRecommendationPreferencesRequest request)
    {
        if (request == null || request.UserId == Guid.Empty)
        {
            return BadRequest(new { error = "UserId is required." });
        }

        if (!CanAccessUser(request.UserId))
        {
            return Forbid();
        }

        if (_preferencesStore == null)
        {
            return Ok(new UserRecommendationPreferences
            {
                UserId = request.UserId,
                PreferLongerSeries = request.PreferLongerSeries,
                PreferredMinEpisodes = Math.Clamp(request.PreferredMinEpisodes > 0 ? request.PreferredMinEpisodes : 13, 1, 200),
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
        }

        var updated = _preferencesStore.SetPreferences(
            request.UserId,
            request.PreferLongerSeries,
            request.PreferredMinEpisodes);
        _cacheStore.InvalidateUser(request.UserId);
        return Ok(updated);
    }
}
