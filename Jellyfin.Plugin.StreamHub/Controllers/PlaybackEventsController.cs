using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Exposes live background MKV cache state and monotonically sequenced playback events
/// for SmartHome Launcher and companion clients.
/// </summary>
[ApiController]
[Authorize]
[Route("StreamHub")]
public sealed class PlaybackEventsController : ControllerBase
{
    /// <summary>Returns active, ready, and recently failed StreamHub MKV cache entries.</summary>
    [HttpGet("Cache/Status")]
    public ActionResult GetCacheStatus() => Ok(StreamCacheEventHub.GetActiveSnapshot());

    /// <summary>Returns all StreamHub playback/cache events strictly newer than <paramref name="since"/>.</summary>
    [HttpGet("Playback/Events")]
    public ActionResult GetPlaybackEvents([FromQuery] long since = 0)
    {
        var (latestSeq, events) = StreamCacheEventHub.GetEventsSince(since);
        return Ok(new { latestSeq, events });
    }
}
