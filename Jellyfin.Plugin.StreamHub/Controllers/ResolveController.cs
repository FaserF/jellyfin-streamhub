using System;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Unified playback resolver endpoint for SmartHome Launcher and companion clients.
/// </summary>
[ApiController]
[Authorize]
[Route("StreamHub")]
public sealed class ResolveController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="ResolveController"/> class.</summary>
    public ResolveController(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Resolves a TMDB ID / title to a playable Jellyfin or StreamHub item URL when available.
    /// </summary>
    [HttpGet("resolve")]
    public ActionResult Resolve(
        [FromQuery] int? tmdbId = null,
        [FromQuery] string type = "movie",
        [FromQuery] string title = "")
    {
        var kind = string.Equals(type, "tv", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "series", StringComparison.OrdinalIgnoreCase)
            ? BaseItemKind.Series
            : BaseItemKind.Movie;

        BaseItem? match = null;
        if (tmdbId.HasValue && tmdbId.Value > 0)
        {
            var tmdbKey = tmdbId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            match = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { kind },
                Recursive = true,
                HasTmdbId = true
            }).FirstOrDefault(i =>
                i.ProviderIds != null
                && i.ProviderIds.TryGetValue(MediaBrowser.Model.Entities.MetadataProvider.Tmdb.ToString(), out var val)
                && string.Equals(val, tmdbKey, StringComparison.OrdinalIgnoreCase));
        }

        if (match == null && !string.IsNullOrWhiteSpace(title))
        {
            match = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { kind },
                Recursive = true,
                SearchTerm = title.Trim()
            }).FirstOrDefault(i =>
                string.Equals(i.Name?.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (match == null)
        {
            return Ok(new
            {
                found = false,
                tmdbId,
                type,
                title,
                itemId = (string?)null,
                streamUrl = (string?)null,
                url = (string?)null,
                direct = false
            });
        }

        var path = match.Path ?? string.Empty;
        var streamUrl = match.IsFolder
            ? (string?)null
            : $"/Videos/{match.Id:N}/stream?static=true";

        return Ok(new
        {
            found = true,
            tmdbId,
            type,
            title = match.Name,
            itemId = match.Id.ToString("N"),
            streamUrl,
            url = streamUrl,
            isStrm = path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase),
            direct = !match.IsFolder
        });
    }
}
