using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Exposes Seerr-style multi-source availability checking across all configured sources.
/// </summary>
[ApiController]
[Route("StreamHub/Availability")]
[Route("AnimeKai/Availability")]
public class AvailabilityController : ControllerBase
{
    private readonly UnifiedAvailabilityService _availabilityService;

    public AvailabilityController(
        IHttpClientFactory httpClientFactory,
        ILogger<UnifiedAvailabilityService> logger,
        ILibraryManager libraryManager,
        SeerrBridgeService? seerrBridge = null,
        FilmSources? filmSources = null,
        SourceRegistry? sourceRegistry = null)
    {
        _availabilityService = new UnifiedAvailabilityService(httpClientFactory, logger, libraryManager, seerrBridge, filmSources, sourceRegistry);
    }

    /// <summary>
    /// Lists all configured availability sources.
    /// </summary>
    [HttpGet("Sources")]
    [Authorize]
    public ActionResult<IReadOnlyList<string>> GetSources()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return Ok(UnifiedAvailabilityService.ListConfiguredSources(cfg));
    }

    /// <summary>
    /// Checks availability, qualities, and audio tracks across all configured sources in uniform Seerr style.
    /// </summary>
    [HttpGet("Check")]
    [Authorize]
    public async Task<ActionResult<UnifiedAvailabilityReport>> CheckAsync(
        [FromQuery] string query,
        [FromQuery] string? mediaType = "tv",
        [FromQuery] string? tmdbId = null,
        [FromQuery] string? tvdbId = null,
        [FromQuery] string? imdbId = null,
        [FromQuery] bool reportToSeerr = false,
        [FromQuery] string? altTitle = null,
        [FromQuery] int? season = null,
        [FromQuery] bool forceAll = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return BadRequest(new { error = "query is required" });
        }

        var report = await _availabilityService.CheckAllSourcesAsync(
            query,
            mediaType,
            tmdbId,
            tvdbId,
            imdbId,
            reportToSeerr,
            cancellationToken: cancellationToken,
            altTitle: altTitle,
            season: season,
            forceAll: forceAll).ConfigureAwait(false);
        return Ok(report);
    }

    /// <summary>
    /// Returns only sources offering a strictly better quality or real dub upgrade over the current item.
    /// </summary>
    [HttpGet("Upgrades")]
    [Authorize]
    public async Task<ActionResult<object>> CheckUpgradesAsync(
        [FromQuery] string query,
        [FromQuery] string? currentQuality = null,
        [FromQuery] bool currentHasDub = false,
        [FromQuery] string? mediaType = "tv",
        [FromQuery] string? tmdbId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return BadRequest(new { error = "query is required" });
        }

        var report = await _availabilityService.CheckAllSourcesAsync(
            query, mediaType, tmdbId, reportToSeerr: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        var upgrades = new List<SourceAvailabilityMatch>();
        foreach (var src in report.Sources)
        {
            if (UnifiedAvailabilityProviders.IsUpgradeOver(src, currentQuality, currentHasDub))
            {
                upgrades.Add(src);
            }
        }

        return Ok(new
        {
            query = report.Query,
            currentQuality,
            currentHasDub,
            upgradeCount = upgrades.Count,
            upgrades,
            checkedAtUtc = report.CheckedAtUtc,
        });
    }
}
