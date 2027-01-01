using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// REST API controller for personalized recommendations, cached 3-bucket evening feeds, dismissals, and 1-click requests.
/// Self-users may access their own resources; admin-only endpoints require <see cref="Policies.RequiresElevation"/>.
/// </summary>
[ApiController]
[Route("StreamHub/Recommendations")]
[Route("AnimeKai/Recommendations")]
[Authorize]
public partial class RecommendationsController : ControllerBase
{
    private readonly AiRecommendationService _recommendationService;
    private readonly UserTasteProfileService _tasteService;
    private readonly RecommendationDismissalStore _dismissalStore;
    private readonly RecommendationCacheStore _cacheStore;
    private readonly StreamRequestService _requestService;
    private readonly SeerrBridgeService _seerrBridge;
    private readonly IUserManager _userManager;
    private readonly ILogger<RecommendationsController> _logger;
    private readonly RecommendationPreferencesStore? _preferencesStore;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecommendationsController"/> class.
    /// </summary>
    public RecommendationsController(
        AiRecommendationService recommendationService,
        UserTasteProfileService tasteService,
        RecommendationDismissalStore dismissalStore,
        RecommendationCacheStore cacheStore,
        StreamRequestService requestService,
        SeerrBridgeService seerrBridge,
        IUserManager userManager,
        ILogger<RecommendationsController> logger,
        RecommendationPreferencesStore? preferencesStore = null)
    {
        _recommendationService = recommendationService;
        _tasteService = tasteService;
        _dismissalStore = dismissalStore;
        _cacheStore = cacheStore;
        _requestService = requestService;
        _seerrBridge = seerrBridge;
        _userManager = userManager;
        _logger = logger;
        _preferencesStore = preferencesStore;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private bool CanAccessUser(Guid targetUserId)
    {
        if (User.IsInRole("Administrator"))
        {
            return true;
        }

        var rawCaller = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(rawCaller, out var callerId) || callerId == Guid.Empty)
        {
            return false;
        }

        if (callerId == targetUserId)
        {
            return true;
        }

        var callerUser = _userManager.GetUserById(callerId);
        return callerUser?.HasPermission(PermissionKind.IsAdministrator) == true;
    }

    private static List<Guid>? ParseGuidCsv(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var list = new List<Guid>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Guid.TryParse(part, out var guid))
            {
                list.Add(guid);
            }
        }

        return list.Count > 0 ? list : null;
    }

    private static List<string>? ParseStringCsv(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? null
            : new List<string>(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// Lists all Jellyfin users and their eligible libraries for recommendation filtering (admin only).
    /// </summary>
    [HttpGet("Users")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<List<RecommendationUserInfo>> GetUsers()
        => Ok(_tasteService.GetUsersWithLibraries(Config));

    /// <summary>
    /// Returns adaptive recommendation cache &amp; feature-usage telemetry for all users (admin only).
    /// </summary>
    [HttpGet("CacheStatus")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<RecommendationCacheStatusResponse> GetCacheStatus()
    {
        var snap = _cacheStore.GetStatusSnapshot();
        foreach (var u in snap.Users)
        {
            if (string.IsNullOrWhiteSpace(u.Username))
            {
                u.Username = _userManager.GetUserById(u.UserId)?.Username ?? string.Empty;
            }
        }

        return Ok(snap);
    }

    /// <summary>
    /// Serves the unified 3-bucket Evening Feed (catch-up new episodes + local library picks + Seerr discovery picks)
    /// from persistent cache with 0 live AI tokens when warm.
    /// </summary>
    [HttpGet("EveningFeed")]
    [HttpGet("Evening")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EveningFeedResponse>> GetEveningFeed(
        [FromQuery] Guid userId,
        [FromQuery] string preset = "all",
        [FromQuery] int count = 12,
        [FromQuery] bool includeCatchUpNewEpisodes = true,
        [FromQuery] bool useCache = true,
        [FromQuery] bool forceRefresh = false,
        [FromQuery] string surface = "launcher_home",
        [FromQuery] string? moodPrompt = null,
        [FromQuery] string? mediaType = null,
        [FromQuery] double? minRating = null,
        [FromQuery] int? minVoteCount = null,
        [FromQuery] int? minYear = null,
        [FromQuery] int? maxYear = null,
        [FromQuery] int minEpisodes = 6,
        [FromQuery] string? audioPreference = null,
        [FromQuery] int? seriesRatioPct = null,
        [FromQuery] int? animeRatioPct = null,
        [FromQuery] string? excludedTags = null,
        [FromQuery] string? excludedGenres = null,
        [FromQuery] string? excludedLanguages = null,
        [FromQuery] bool? excludeInProgress = null,
        [FromQuery] bool? enableEarlyDropPenalty = null,
        [FromQuery] string? libraryIds = null,
        [FromQuery] string? libraryNames = null,
        [FromQuery] string? localLibraryIds = null,
        [FromQuery] string? localLibraryNames = null,
        [FromQuery] string? language = null,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return BadRequest(new { error = "userId is required." });
        }

        if (!CanAccessUser(userId))
        {
            return Forbid();
        }

        try
        {
            var req = new EveningFeedRequest
            {
                UserId = userId,
                Preset = string.IsNullOrWhiteSpace(preset) ? "all" : preset,
                Count = count,
                IncludeCatchUpNewEpisodes = includeCatchUpNewEpisodes,
                UseCache = useCache,
                ForceRefresh = forceRefresh,
                Surface = string.IsNullOrWhiteSpace(surface) ? "launcher_home" : surface,
                MoodPrompt = moodPrompt,
                MediaType = string.IsNullOrWhiteSpace(mediaType) ? "mix_all" : mediaType,
                MinRating = minRating,
                MinVoteCount = minVoteCount,
                MinYear = minYear,
                MaxYear = maxYear,
                MinEpisodes = minEpisodes,
                AudioPreference = audioPreference ?? string.Empty,
                SeriesRatioPct = seriesRatioPct,
                AnimeRatioPct = animeRatioPct,
                ExcludedTags = excludedTags,
                ExcludedGenres = excludedGenres,
                ExcludedLanguages = excludedLanguages,
                ExcludeInProgress = excludeInProgress,
                EnableEarlyDropPenalty = enableEarlyDropPenalty,
                LibraryIds = ParseGuidCsv(libraryIds),
                LibraryNames = ParseStringCsv(libraryNames),
                LocalLibraryIds = ParseGuidCsv(localLibraryIds),
                LocalLibraryNames = ParseStringCsv(localLibraryNames),
                Language = language
            };

            var feed = await _recommendationService.GenerateEveningFeedAsync(req, Config, cancellationToken).ConfigureAwait(false);
            return Ok(feed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || HttpContext.RequestAborted.IsCancellationRequested)
        {
            return StatusCode(499);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "EveningFeed failed for user {UserId}", userId);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "Recommendation service temporarily unavailable." });
        }
    }

    /// <summary>
    /// Generates personalized AI or Seerr recommendations on demand via GET query parameters.
    /// </summary>
    [HttpGet("Generate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<RecommendationResponse>> GenerateGet(
        [FromQuery] Guid userId,
        [FromQuery] string? mediaType = null,
        [FromQuery] int count = 8,
        [FromQuery] int? movieCount = null,
        [FromQuery] int? seriesCount = null,
        [FromQuery] string? source = null,
        [FromQuery] double? minRating = null,
        [FromQuery] int? minVoteCount = null,
        [FromQuery] int? minYear = null,
        [FromQuery] int? maxYear = null,
        [FromQuery] int minEpisodes = 24,
        [FromQuery] string? audioPreference = null,
        [FromQuery] string? moodPrompt = null,
        [FromQuery] bool? localOnly = null,
        [FromQuery] string? libraryIds = null,
        [FromQuery] string? libraryNames = null,
        [FromQuery] string? localLibraryIds = null,
        [FromQuery] string? localLibraryNames = null,
        [FromQuery] int? seriesRatioPct = null,
        [FromQuery] int? animeRatioPct = null,
        [FromQuery] string? excludedTags = null,
        [FromQuery] string? excludedGenres = null,
        [FromQuery] string? excludedLanguages = null,
        [FromQuery] string? preset = null,
        [FromQuery] bool includeCatchUpNewEpisodes = true,
        [FromQuery] bool useCache = true,
        [FromQuery] bool forceRefresh = false,
        [FromQuery] string? surface = null,
        [FromQuery] bool? excludeInProgress = null,
        [FromQuery] bool? enableEarlyDropPenalty = null,
        [FromQuery] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var req = new RecommendationRequest
        {
            UserId = userId,
            MediaType = mediaType ?? string.Empty,
            Count = count,
            MovieCount = movieCount,
            SeriesCount = seriesCount,
            Source = source,
            LocalOnly = localOnly,
            MinRating = minRating,
            LibraryIds = ParseGuidCsv(libraryIds),
            LibraryNames = ParseStringCsv(libraryNames),
            LocalLibraryIds = ParseGuidCsv(localLibraryIds),
            LocalLibraryNames = ParseStringCsv(localLibraryNames),
            MinVoteCount = minVoteCount,
            MinYear = minYear,
            MaxYear = maxYear,
            MinEpisodes = minEpisodes,
            AudioPreference = audioPreference ?? string.Empty,
            MoodPrompt = moodPrompt,
            SeriesRatioPct = seriesRatioPct,
            AnimeRatioPct = animeRatioPct,
            ExcludedTags = excludedTags,
            ExcludedGenres = excludedGenres,
            ExcludedLanguages = excludedLanguages,
            Preset = preset,
            IncludeCatchUpNewEpisodes = includeCatchUpNewEpisodes,
            UseCache = useCache,
            ForceRefresh = forceRefresh,
            Surface = surface,
            ExcludeInProgress = excludeInProgress,
            EnableEarlyDropPenalty = enableEarlyDropPenalty,
            DryRun = dryRun
        };

        return Generate(req, cancellationToken);
    }

    /// <summary>
    /// Generates personalized AI recommendations on demand for the specified user and filters.
    /// </summary>
    [HttpPost("Generate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecommendationResponse>> Generate(
        [FromBody] RecommendationRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null || request.UserId == Guid.Empty)
        {
            return BadRequest(new { error = "UserId is required." });
        }

        if (!CanAccessUser(request.UserId))
        {
            return Forbid();
        }

        try
        {
            var result = await _recommendationService.GenerateAsync(request, Config, cancellationToken).ConfigureAwait(false);
            return Ok(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || HttpContext.RequestAborted.IsCancellationRequested)
        {
            return StatusCode(499);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "AI recommendation generation failed for user {UserId}", request.UserId);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "Recommendation service temporarily unavailable." });
        }
    }

    /// <summary>
    /// Submits a 1-click request for a recommended title via Seerr and/or StreamRequestService.
    /// </summary>
    [HttpPost("Request")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<object>> RequestTitle(
        [FromBody] SubmitRecommendationRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest(new { error = "Title is required." });
        }

        if (request.UserId != Guid.Empty && !CanAccessUser(request.UserId))
        {
            return Forbid();
        }

        var username = request.UserId != Guid.Empty
            ? _userManager.GetUserById(request.UserId)?.Username ?? "User"
            : User.Identity?.Name ?? "User";

        var mode = (request.DeliveryMode ?? Config.AutoRecommendDeliveryMode ?? "auto").Trim().ToLowerInvariant();
        if (mode == "seerr" && request.TmdbId.HasValue && request.TmdbId.Value > 0)
        {
            var ok = await _seerrBridge.RequestMediaAsync(request.Title.Trim(), request.TmdbId.Value, request.MediaType, Config, cancellationToken).ConfigureAwait(false);
            return Ok(new { title = request.Title.Trim(), deliveryMode = "seerr", requested = ok, status = ok ? "Requested in Seerr" : "Seerr request failed" });
        }

        var record = await _requestService.SubmitRequestAsync(
            request.Title.Trim(),
            request.Slug,
            request.TmdbId,
            username,
            cancellationToken).ConfigureAwait(false);

        if (mode == "both" && request.TmdbId.HasValue && request.TmdbId.Value > 0)
        {
            await _seerrBridge.RequestMediaAsync(request.Title.Trim(), request.TmdbId.Value, request.MediaType, Config, cancellationToken).ConfigureAwait(false);
        }

        return Ok(record);
    }

    /// <summary>
    /// Triggers the SuggestArr-parity auto-recommendation run on demand (admin only).
    /// </summary>
    [HttpPost("RunAuto")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<object>> RunAuto(CancellationToken cancellationToken)
    {
        var count = await _recommendationService.RunAutoProvisionAsync(Config, cancellationToken).ConfigureAwait(false);
        return Ok(new { provisioned = count, dryRun = Config.AutoRecommendDryRun });
    }

    /// <summary>
    /// Lists all dismissed / already-seen titles for a user.
    /// </summary>
    [HttpGet("Dismissals")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<IReadOnlyList<DismissedTitleEntry>> GetDismissals([FromQuery] Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return BadRequest(new { error = "userId is required." });
        }

        if (!CanAccessUser(userId))
        {
            return Forbid();
        }

        return Ok(_dismissalStore.GetDismissed(userId));
    }

    /// <summary>
    /// Marks a title as already seen or not interested so it is excluded from future recommendations.
    /// </summary>
    [HttpPost("Dismiss")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<DismissedTitleEntry> Dismiss([FromBody] DismissRecommendationRequest request)
    {
        if (request == null || request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest(new { error = "UserId and Title are required." });
        }

        if (!CanAccessUser(request.UserId))
        {
            return Forbid();
        }

        var res = _dismissalStore.AddDismissal(request.UserId, request.Title, request.Reason);
        _cacheStore.InvalidateUser(request.UserId);
        return Ok(res);
    }

    /// <summary>
    /// Removes a previously dismissed title for a user.
    /// </summary>
    [HttpDelete("Dismiss")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult RemoveDismissal([FromQuery] Guid userId, [FromQuery] string title)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(title))
        {
            return BadRequest(new { error = "userId and title are required." });
        }

        if (!CanAccessUser(userId))
        {
            return Forbid();
        }

        var removed = _dismissalStore.RemoveDismissal(userId, title);
        if (removed) _cacheStore.InvalidateUser(userId);
        return Ok(new { removed });
    }
}
