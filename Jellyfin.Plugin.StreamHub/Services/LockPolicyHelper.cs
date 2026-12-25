namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Centralized policy determining when local/internal or fan-edit items should be locked
/// (<c>IsLocked = true</c> / <c>&lt;lockdata&gt;true&lt;/lockdata&gt;</c>).
/// Regular internal library items (/data/tv, /data/movies, Consumet .strm, Sonarr/Radarr) are never locked.
/// </summary>
public static class LockPolicyHelper
{
    /// <summary>
    /// Returns true only for complete, authoritative fan-edit items (e.g. Re:Zero Perfect Run, One Pace,
    /// Naruto Kai, Bleach Kai) that have a valid title, valid plot, and (for episodes) season/episode numbers.
    /// </summary>
    public static bool ShouldLockItem(
        bool isFanEdit,
        bool hasValidTitle,
        bool hasValidPlot,
        bool isEpisode,
        int? seasonNumber = null,
        int? episodeNumber = null)
    {
        if (!isFanEdit || !hasValidTitle || !hasValidPlot)
        {
            return false;
        }

        if (isEpisode)
        {
            return seasonNumber is >= 0 && episodeNumber is > 0;
        }

        return true;
    }
}
