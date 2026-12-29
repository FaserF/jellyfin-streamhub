using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public partial class RecommendationsController
{
    /// <summary>
    /// HomeScreenSections endpoint exposing personalized StreamHub Evening Picks and Seerr Discovery Picks
    /// directly from the warm EveningFeed cache (0 live AI tokens on home render).
    /// </summary>
    [HttpGet("Sections/{sectionId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QueryResult<BaseItemDto>>> GetHomeSectionItems(
        [FromRoute] string sectionId,
        [FromQuery] Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var resolvedUserId = ResolveSectionUserId(userId);
        if (resolvedUserId == Guid.Empty)
        {
            return Ok(new QueryResult<BaseItemDto>(Array.Empty<BaseItemDto>()));
        }

        if (!CanAccessUser(resolvedUserId))
        {
            return Forbid();
        }

        var feed = await _recommendationService.GenerateEveningFeedAsync(
            new EveningFeedRequest
            {
                UserId = resolvedUserId,
                Preset = "all",
                Count = 20,
                IncludeCatchUpNewEpisodes = true,
                UseCache = true,
                ForceRefresh = false,
                Surface = "home_screen_sections"
            },
            Config,
            cancellationToken).ConfigureAwait(false);

        var items = string.Equals(sectionId, "seerr-picks", StringComparison.OrdinalIgnoreCase)
            ? feed.SeerrDiscoveryPicks
            : feed.LocalLibraryPicks;

        var dtos = items.Take(20).Select(ToSectionDto).ToArray();
        return Ok(new QueryResult<BaseItemDto>(dtos) { TotalRecordCount = dtos.Length });
    }

    private Guid ResolveSectionUserId(Guid? explicitUserId)
    {
        if (explicitUserId.HasValue && explicitUserId.Value != Guid.Empty)
        {
            return explicitUserId.Value;
        }

        var rawCaller = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(rawCaller, out var callerId) ? callerId : Guid.Empty;
    }

    private static BaseItemDto ToSectionDto(RecommendationItem item)
    {
        var isMovie = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase);
        var id = item.ItemId ?? (item.TmdbId.HasValue
            ? Guid.Parse($"00000000-0000-0000-0000-{item.TmdbId.Value:D12}")
            : Guid.NewGuid());
        var dto = new BaseItemDto
        {
            Id = id,
            Name = item.Title,
            ProductionYear = item.Year,
            Overview = item.Reason,
            Type = isMovie ? BaseItemKind.Movie : BaseItemKind.Series,
            CommunityRating = item.Rating.HasValue ? (float)item.Rating.Value : null,
            Genres = item.Genres?.ToArray() ?? Array.Empty<string>(),
            IsFolder = !isMovie,
            ImageTags = new Dictionary<MediaBrowser.Model.Entities.ImageType, string>()
        };

        if (item.TmdbId.HasValue)
        {
            dto.ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Tmdb"] = item.TmdbId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
        }

        return dto;
    }
}
