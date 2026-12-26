using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Exposes merged FMHY Live TV / IPTV M3U8 playlists and admin source diagnostics.
/// </summary>
[ApiController]
[Route("StreamHub/LiveTv")]
public sealed class LiveTvController(LiveTvPlaylistService playlistService) : ControllerBase
{
    [HttpGet("playlist.m3u")]
    [AllowAnonymous]
    [Produces("audio/x-mpegurl")]
    public async Task<IActionResult> GetPlaylist(
        [FromQuery] string? sources = null,
        [FromQuery] string? countries = null,
        [FromQuery] string? group = null,
        CancellationToken ct = default)
    {
        var remoteIp = HttpContext.Connection.RemoteIpAddress;
        var hasForwarded = Request.Headers.ContainsKey("X-Forwarded-For") || Request.Headers.ContainsKey("X-Real-IP");
        var isDirectLoopback = remoteIp is not null && IPAddress.IsLoopback(remoteIp) && !hasForwarded;
        if (User?.Identity?.IsAuthenticated != true && !isDirectLoopback)
        {
            return Unauthorized();
        }

        var sourceList = string.IsNullOrWhiteSpace(sources)
            ? null
            : sources.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var countryList = string.IsNullOrWhiteSpace(countries)
            ? null
            : countries.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var m3u = await playlistService
            .BuildMergedPlaylistAsync(StreamingRuntime.Config, sourceList, countryList, group, ct)
            .ConfigureAwait(false);

        return Content(m3u, "audio/x-mpegurl");
    }

    [HttpGet("sources")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<IReadOnlyList<LiveTvSourceStatus>> GetSources() =>
        Ok(playlistService.GetStatuses(StreamingRuntime.Config));
}
