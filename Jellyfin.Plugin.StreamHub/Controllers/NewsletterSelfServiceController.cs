using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services.Newsletter;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public sealed class NewsletterPreferenceUpdateRequest
{
    public bool Enabled { get; set; } = true;
    public bool? IncludeAnime { get; set; }
    public bool IncludeWatchedOrInProgress { get; set; } = false;
    public string ContentScope { get; set; } = "all";
    public string Frequency { get; set; } = "weekly";
    public string? Language { get; set; }
    public string? EmailOverride { get; set; }
}

public sealed class NewsletterPreviewRequest
{
    public bool? IncludeAnime { get; set; }
    public bool? IncludeWatchedOrInProgress { get; set; }
    public string? ContentScope { get; set; }
    public string? Frequency { get; set; }
    public string? Language { get; set; }
    public int? Days { get; set; }
}

/// <summary>
/// Self-service newsletter portal and signed one-click unsubscribe endpoints.
/// All authenticated endpoints strictly operate on the caller's own Jellyfin UserId claim.
/// </summary>
[ApiController]
[Route("StreamHub/Newsletter")]
public sealed class NewsletterSelfServiceController : ControllerBase
{
    private static readonly TimeSpan TestEmailCooldown = TimeSpan.FromMinutes(2);
    private static readonly ConcurrentDictionary<Guid, DateTime> LastTestByUser = new();

    private readonly NewsletterUserPreferencesStore _preferencesStore;
    private readonly JellyfinNewsletterService _newsletterService;
    private readonly IUserManager _userManager;

    public NewsletterSelfServiceController(
        NewsletterUserPreferencesStore preferencesStore,
        JellyfinNewsletterService newsletterService,
        IUserManager userManager)
    {
        _preferencesStore = preferencesStore;
        _newsletterService = newsletterService;
        _userManager = userManager;
    }

    [HttpGet("SelfService")]
    [AllowAnonymous]
    [Produces("text/html")]
    public ActionResult GetSelfServicePage()
    {
        var resName = $"{typeof(Plugin).Namespace}.Web.newsletterSelfService.html";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
        if (stream == null)
        {
            return NotFound("Self-service portal resource not found.");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Content(reader.ReadToEnd(), "text/html; charset=utf-8");
    }

    /// <summary>
    /// Returns the structured 3-section personalized weekly digest JSON (reusing cached recommendations with 0 extra AI tokens).
    /// </summary>
    [HttpGet("Digest")]
    [HttpGet("/StreamHub/Recommendations/Digest")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<WeeklyDigestResponse>> GetWeeklyDigest(
        [FromQuery] Guid? userId = null,
        [FromQuery] string? language = null,
        [FromQuery] bool useCache = true,
        CancellationToken cancellationToken = default)
    {
        var isAdminRole = User.IsInRole("Administrator");
        if (!TryGetAuthenticatedUserId(out var callerId))
        {
            if (isAdminRole && userId.HasValue && userId.Value != Guid.Empty)
            {
                callerId = userId.Value;
            }
            else
            {
                return Unauthorized(new { Message = "Authenticated Jellyfin user claim required." });
            }
        }

        var targetId = userId.HasValue && userId.Value != Guid.Empty ? userId.Value : callerId;
        if (targetId != callerId)
        {
            var caller = _userManager.GetUserById(callerId);
            var isAdmin = isAdminRole || caller?.HasPermission(PermissionKind.IsAdministrator) == true;
            if (!isAdmin)
            {
                return Forbid();
            }
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var digest = await _newsletterService.BuildWeeklyDigestForUserAsync(targetId, config, language, useCache, cancellationToken).ConfigureAwait(false);
        return Ok(digest);
    }

    /// <summary>
    /// Lists per-user newsletter preferences across all Jellyfin users (admin only).
    /// </summary>
    [HttpGet("Admin/UserPreferences")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> AdminGetUserPreferences(CancellationToken cancellationToken = default)
    {
        var prefs = await _preferencesStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var byId = prefs.ToDictionary(p => p.UserId);
        var rows = new List<object>();
        foreach (var u in _userManager.GetUsers())
        {
            var pref = byId.TryGetValue(u.Id, out var found)
                ? found
                : new NewsletterUserPreference { UserId = u.Id, Username = u.Username };
            rows.Add(new
            {
                userId = u.Id,
                username = u.Username,
                enabled = pref.Enabled,
                includeAnime = pref.IncludeAnime,
                includeWatchedOrInProgress = pref.IncludeWatchedOrInProgress,
                contentScope = pref.ContentScope,
                frequency = pref.Frequency,
                language = pref.Language,
                emailOverride = pref.EmailOverride,
                lastSentUtc = pref.LastSentUtc
            });
        }

        return Ok(rows);
    }

    /// <summary>
    /// Updates a specific user's newsletter preferences including <c>IncludeWatchedOrInProgress</c> (admin only).
    /// </summary>
    [HttpPut("Admin/UserPreferences/{userId:guid}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> AdminUpdateUserPreferences(
        Guid userId,
        [FromBody] NewsletterPreferenceUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        var user = _userManager.GetUserById(userId);
        if (user == null)
        {
            return NotFound(new { Message = "User not found." });
        }

        var scope = (request.ContentScope ?? "all").Trim().ToLowerInvariant();
        if (scope is not ("all" or "movies" or "series"))
        {
            return BadRequest(new { Message = "ContentScope must be one of: all, movies, series." });
        }

        var frequency = (request.Frequency ?? "weekly").Trim().ToLowerInvariant();
        if (frequency is not ("weekly" or "biweekly" or "monthly"))
        {
            return BadRequest(new { Message = "Frequency must be one of: weekly, biweekly, monthly." });
        }

        string? language = string.IsNullOrWhiteSpace(request.Language) ? null : request.Language.Trim().ToLowerInvariant();
        if (language is not (null or "de" or "en"))
        {
            return BadRequest(new { Message = "Language must be empty, 'de', or 'en'." });
        }

        string? emailOverride = string.IsNullOrWhiteSpace(request.EmailOverride) ? null : request.EmailOverride.Trim();
        if (emailOverride != null && !IsValidEmail(emailOverride))
        {
            return BadRequest(new { Message = "Invalid email address format." });
        }

        var saved = await _preferencesStore.UpsertAsync(new NewsletterUserPreference
        {
            UserId = userId,
            Username = user.Username,
            Enabled = request.Enabled,
            IncludeAnime = request.IncludeAnime,
            IncludeWatchedOrInProgress = request.IncludeWatchedOrInProgress,
            ContentScope = scope,
            Frequency = frequency,
            Language = language,
            EmailOverride = emailOverride
        }, cancellationToken).ConfigureAwait(false);

        return Ok(saved);
    }

    [HttpGet("Me")]
    [Authorize]
    public async Task<ActionResult> GetMyPreferences(CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var userId))
        {
            return Unauthorized(new { Message = "Authenticated Jellyfin user claim required." });
        }

        var user = _userManager.GetUserById(userId);
        if (user == null)
        {
            return NotFound(new { Message = "User not found." });
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var pref = await _preferencesStore.GetOrDefaultAsync(userId, user.Username, cancellationToken).ConfigureAwait(false);
        var resolvedEmail = await _newsletterService.ResolveUserEmailAsync(config, userId, user.Username, pref, cancellationToken).ConfigureAwait(false);
        var effectiveIncludeAnime = JellyfinNewsletterService.ResolveEffectiveIncludeAnime(user.Username, resolvedEmail, pref, config);
        var globallyExcluded = JellyfinNewsletterService.IsUserInList(config.NewsletterExcludedUsers, user.Username, resolvedEmail);

        return Ok(new
        {
            userId = user.Id,
            username = user.Username,
            enabled = pref.Enabled,
            includeAnime = pref.IncludeAnime,
            effectiveIncludeAnime,
            includeWatchedOrInProgress = pref.IncludeWatchedOrInProgress,
            contentScope = pref.ContentScope,
            frequency = pref.Frequency,
            language = pref.Language,
            effectiveLanguage = !string.IsNullOrWhiteSpace(pref.Language) ? pref.Language : config.NewsletterLanguage,
            emailOverride = pref.EmailOverride,
            resolvedEmail,
            lastSentUtc = pref.LastSentUtc,
            updatedUtc = pref.UpdatedUtc,
            globallyExcluded
        });
    }

    [HttpPut("Me")]
    [Authorize]
    public async Task<ActionResult> UpdateMyPreferences(
        [FromBody] NewsletterPreferenceUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var userId))
        {
            return Unauthorized(new { Message = "Authenticated Jellyfin user claim required." });
        }

        var user = _userManager.GetUserById(userId);
        if (user == null)
        {
            return NotFound(new { Message = "User not found." });
        }

        var scope = (request.ContentScope ?? "all").Trim().ToLowerInvariant();
        if (scope is not ("all" or "movies" or "series"))
        {
            return BadRequest(new { Message = "ContentScope must be one of: all, movies, series." });
        }

        var frequency = (request.Frequency ?? "weekly").Trim().ToLowerInvariant();
        if (frequency is not ("weekly" or "biweekly" or "monthly"))
        {
            return BadRequest(new { Message = "Frequency must be one of: weekly, biweekly, monthly." });
        }

        string? language = string.IsNullOrWhiteSpace(request.Language) ? null : request.Language.Trim().ToLowerInvariant();
        if (language is not (null or "de" or "en"))
        {
            return BadRequest(new { Message = "Language must be empty, 'de', or 'en'." });
        }

        string? emailOverride = string.IsNullOrWhiteSpace(request.EmailOverride) ? null : request.EmailOverride.Trim();
        if (emailOverride != null && !IsValidEmail(emailOverride))
        {
            return BadRequest(new { Message = "Invalid email address format." });
        }

        var saved = await _preferencesStore.UpsertAsync(new NewsletterUserPreference
        {
            UserId = userId,
            Username = user.Username,
            Enabled = request.Enabled,
            IncludeAnime = request.IncludeAnime,
            IncludeWatchedOrInProgress = request.IncludeWatchedOrInProgress,
            ContentScope = scope,
            Frequency = frequency,
            Language = language,
            EmailOverride = emailOverride
        }, cancellationToken).ConfigureAwait(false);

        return Ok(saved);
    }

    [HttpPost("Me/Preview")]
    [Authorize]
    public async Task<ActionResult> PreviewMyNewsletter(
        [FromBody] NewsletterPreviewRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var userId))
        {
            return Unauthorized(new { Message = "Authenticated Jellyfin user claim required." });
        }

        var user = _userManager.GetUserById(userId);
        if (user == null)
        {
            return NotFound(new { Message = "User not found." });
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var saved = await _preferencesStore.GetOrDefaultAsync(userId, user.Username, cancellationToken).ConfigureAwait(false);
        var effective = new NewsletterUserPreference
        {
            UserId = userId,
            Username = user.Username,
            Enabled = saved.Enabled,
            IncludeAnime = request != null ? request.IncludeAnime : saved.IncludeAnime,
            IncludeWatchedOrInProgress = request?.IncludeWatchedOrInProgress ?? saved.IncludeWatchedOrInProgress,
            ContentScope = !string.IsNullOrWhiteSpace(request?.ContentScope) ? request.ContentScope.Trim().ToLowerInvariant() : saved.ContentScope,
            Frequency = !string.IsNullOrWhiteSpace(request?.Frequency) ? request.Frequency.Trim().ToLowerInvariant() : saved.Frequency,
            Language = request != null ? (string.IsNullOrWhiteSpace(request.Language) ? null : request.Language.Trim().ToLowerInvariant()) : saved.Language,
            EmailOverride = saved.EmailOverride,
            LastSentUtc = saved.LastSentUtc
        };

        var days = request?.Days is > 0 ? Math.Clamp(request.Days.Value, 1, 90) : (int?)null;
        var (subject, html, movies, series, periodStart, periodEnd) = await _newsletterService
            .PreviewForUserAsync(config, userId, effective, days, cancellationToken)
            .ConfigureAwait(false);

        return Ok(new
        {
            subject,
            html,
            movieCount = movies,
            seriesCount = series,
            periodStartUtc = periodStart,
            periodEndUtc = periodEnd
        });
    }

    [HttpPost("Me/Test")]
    [Authorize]
    public async Task<ActionResult> SendMyTestNewsletter(CancellationToken cancellationToken = default)
    {
        if (!TryGetAuthenticatedUserId(out var userId))
        {
            return Unauthorized(new { Message = "Authenticated Jellyfin user claim required." });
        }

        var now = DateTime.UtcNow;
        if (LastTestByUser.TryGetValue(userId, out var lastUtc) && (now - lastUtc) < TestEmailCooldown)
        {
            var retryAfter = (int)Math.Ceiling((TestEmailCooldown - (now - lastUtc)).TotalSeconds);
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                Message = $"Please wait {retryAfter}s before sending another test newsletter.",
                RetryAfterSeconds = retryAfter
            });
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var (sent, movies, series, message) = await _newsletterService
            .SendTestForUserAsync(config, userId, cancellationToken)
            .ConfigureAwait(false);

        if (!sent)
        {
            return BadRequest(new { Sent = false, MovieCount = movies, SeriesCount = series, Message = message });
        }

        LastTestByUser[userId] = DateTime.UtcNow;
        return Ok(new { Sent = true, MovieCount = movies, SeriesCount = series, Message = message });
    }

    [HttpGet("Unsubscribe")]
    [HttpPost("Unsubscribe")]
    [AllowAnonymous]
    [Produces("text/html")]
    public async Task<ActionResult> Unsubscribe([FromQuery] string? token, CancellationToken cancellationToken = default)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var isDe = string.Equals(config.NewsletterLanguage, "de", StringComparison.OrdinalIgnoreCase);

        if (!_preferencesStore.ValidateUnsubscribeToken(token, out var userId, config))
        {
            var errTitle = isDe ? "Ungültiger oder abgelaufener Link" : "Invalid or Expired Link";
            var errBody = isDe
                ? "Dieser Abmeldelink ist ungültig oder abgelaufen. Du kannst deine Newsletter-Einstellungen jederzeit im Self-Service-Portal anpassen."
                : "This unsubscribe link is invalid or has expired. You can manage your newsletter settings anytime in the self-service portal.";
            return Content(BuildStatusHtml(errTitle, errBody, isDe, isError: true), "text/html; charset=utf-8") is ContentResult cr
                ? new ContentResult { Content = cr.Content, ContentType = cr.ContentType, StatusCode = StatusCodes.Status400BadRequest }
                : BadRequest();
        }

        var user = _userManager.GetUserById(userId);
        await _preferencesStore.MarkUnsubscribedAsync(userId, user?.Username, cancellationToken).ConfigureAwait(false);

        var okTitle = isDe ? "Newsletter erfolgreich abbestellt" : "Unsubscribed Successfully";
        var okBody = isDe
            ? "Du erhältst ab sofort keinen Jellyfin-Newsletter mehr. Falls du deine Meinung änderst, kannst du ihn jederzeit wieder aktivieren."
            : "You will no longer receive the Jellyfin newsletter. If you change your mind, you can re-enable it anytime.";
        return Content(BuildStatusHtml(okTitle, okBody, isDe, isError: false), "text/html; charset=utf-8");
    }

    private bool TryGetAuthenticatedUserId(out Guid userId)
    {
        userId = Guid.Empty;
        var raw = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(raw, out userId) && userId != Guid.Empty;
    }

    internal static bool IsValidEmail(string email)
    {
        try
        {
            var addr = new MailAddress(email);
            return string.Equals(addr.Address, email, StringComparison.OrdinalIgnoreCase) &&
                   addr.Host.Contains('.', StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string BuildStatusHtml(string title, string body, bool isDe, bool isError)
    {
        var lang = isDe ? "de" : "en";
        var btnLabel = isDe ? "Zu den Newsletter-Einstellungen" : "Manage Newsletter Preferences";
        var accent = isError ? "#dc2626" : "#059669";
        return $$"""
<!doctype html>
<html lang="{{lang}}">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<meta name="color-scheme" content="light dark" />
<title>{{WebUtility.HtmlEncode(title)}}</title>
<style>
  :root { color-scheme: light dark; }
  body { margin:0; min-height:100vh; display:grid; place-items:center; padding:20px; font-family:system-ui,-apple-system,sans-serif; background:#0b0e14; color:#e5e7eb; }
  @media (prefers-color-scheme: light) { body { background:#f1f5f9; color:#0f172a; } .card { background:#fff; border-color:#e2e8f0; } p { color:#475569; } }
  .card { max-width:480px; width:100%; background:#141820; border:1px solid #252b38; border-radius:14px; padding:28px; text-align:center; box-shadow:0 12px 30px rgba(0,0,0,.22); }
  .dot { width:48px; height:48px; border-radius:999px; background:{{accent}}; color:#fff; display:inline-grid; place-items:center; font-size:22px; font-weight:700; margin-bottom:14px; }
  h1 { margin:0 0 10px; font-size:20px; }
  p { margin:0 0 22px; font-size:14px; line-height:1.55; color:#94a3b8; }
  a.btn { display:inline-block; padding:11px 22px; border-radius:8px; background:linear-gradient(135deg,#aa5cc3,#00a4dc); color:#fff; text-decoration:none; font-weight:600; font-size:14px; }
</style>
</head>
<body>
  <main class="card">
    <div class="dot">{{(isError ? "!" : "✓")}}</div>
    <h1>{{WebUtility.HtmlEncode(title)}}</h1>
    <p>{{WebUtility.HtmlEncode(body)}}</p>
    <a class="btn" href="/StreamHub/Newsletter/SelfService">{{WebUtility.HtmlEncode(btnLabel)}}</a>
  </main>
</body>
</html>
""";
    }
}
