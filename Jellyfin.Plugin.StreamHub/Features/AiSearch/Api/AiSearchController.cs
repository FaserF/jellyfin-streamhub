using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Configuration;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.History;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Recommend;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Search;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.SearchLog;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Playlists;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Features.AiSearch.Api;

/// <summary>Public request body for a recommendation.</summary>
public class RecommendRequest
{
    /// <summary>Gets or sets the natural-language prompt (optional in surprise mode).</summary>
    public string? Prompt { get; set; }

    /// <summary>Gets or sets an optional per-request result cap.</summary>
    public int? MaxResults { get; set; }

    /// <summary>Gets or sets the UI language ("fr" or "en") to answer in.</summary>
    public string? Locale { get; set; }

    /// <summary>Gets or sets the mode: "normal" (default) or "surprise".</summary>
    public string? Mode { get; set; }

    /// <summary>Gets or sets the search scope: "movies" (default) or "tv".</summary>
    public string? Scope { get; set; }

    /// <summary>Gets or sets a per-request override for including already-watched movies.</summary>
    public bool? IncludeWatched { get; set; }

    /// <summary>
    /// Gets or sets whether to flavor results with the user's taste (favorites,
    /// watch history, taste profile). Default true; false = a neutral search.
    /// </summary>
    public bool? Personalize { get; set; }

    /// <summary>Gets or sets item ids to exclude, used by "show more" to avoid repeats.</summary>
    public string[]? ExcludeItemIds { get; set; }
}

/// <summary>Public request body for adaptive "Help me choose" questions.</summary>
public class InterviewRequest
{
    /// <summary>Gets or sets the user's initial request to tailor the questions to.</summary>
    public string? Prompt { get; set; }

    /// <summary>Gets or sets the UI language ("fr" or "en").</summary>
    public string? Locale { get; set; }
}

/// <summary>Public request body to save a set of movies as a per-user playlist.</summary>
public class PlaylistRequest
{
    /// <summary>Gets or sets the playlist name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets the item ids to add.</summary>
    public string[]? ItemIds { get; set; }
}

/// <summary>
/// Authenticates the caller and returns recommendations. Retrieval is either
/// remote (a search endpoint returns candidates) or local (the plugin's own
/// semantic index, falling back to catalog selection when none is built). Either
/// way the chosen candidates go to an OpenAI-compatible chat endpoint that picks
/// and explains the results.
/// </summary>
[ApiController]
[Route("AiSearch")]
public partial class AiSearchController : ControllerBase
{
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SemanticRetriever _semanticRetriever;
    private readonly SemanticWarmer _warmer;
    private readonly LibraryScope _scope;
    private readonly RemoteSearchClient _remoteSearchClient;
    private readonly DirectChatClient _directChat;
    private readonly IPlaylistManager _playlistManager;
    private readonly HistoryStore _history;
    private readonly TasteProfileStore _taste;
    private readonly UserRatingStore _ratingStore;
    private readonly SearchLogStore _searchLog;
    private readonly Jellyfin.Plugin.StreamHub.Services.Recommendations.UnifiedRatingReader? _unifiedRatings;
    private readonly Jellyfin.Plugin.StreamHub.Services.Recommendations.RecommendationDismissalStore? _dismissalStore;
    private readonly ILogger<AiSearchController> _logger;

    /// <summary>Initializes a new instance of the <see cref="AiSearchController"/> class.</summary>
    public AiSearchController(
        IUserManager userManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        IHttpClientFactory httpClientFactory,
        SemanticRetriever semanticRetriever,
        SemanticWarmer warmer,
        LibraryScope scope,
        RemoteSearchClient remoteSearchClient,
        DirectChatClient directChat,
        IPlaylistManager playlistManager,
        HistoryStore history,
        TasteProfileStore taste,
        UserRatingStore ratingStore,
        SearchLogStore searchLog,
        ILogger<AiSearchController> logger,
        Jellyfin.Plugin.StreamHub.Services.Recommendations.UnifiedRatingReader? unifiedRatings = null,
        Jellyfin.Plugin.StreamHub.Services.Recommendations.RecommendationDismissalStore? dismissalStore = null)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _httpClientFactory = httpClientFactory;
        _semanticRetriever = semanticRetriever;
        _warmer = warmer;
        _scope = scope;
        _remoteSearchClient = remoteSearchClient;
        _directChat = directChat;
        _playlistManager = playlistManager;
        _history = history;
        _taste = taste;
        _ratingStore = ratingStore;
        _searchLog = searchLog;
        _unifiedRatings = unifiedRatings;
        _dismissalStore = dismissalStore;
        _logger = logger;
    }

    // Synthetic request for surprise mode, the model still personalizes via the
    // user's favorites/watched signals, but is steered toward variety.
    private const string SurprisePrompt =
        "Surprise me. From the candidates, pick a delightfully varied, unexpected mix I might enjoy " +
        "but would not think to search for. Favor variety across genres and eras over obvious blockbusters.";

    private static PluginConfiguration Config => Jellyfin.Plugin.StreamHub.Plugin.Instance!.Configuration.AiSearch;

    private static bool IsRemoteRetrieval =>
        string.Equals(Config.RetrievalMode, "remote", StringComparison.OrdinalIgnoreCase);

    private static string ClientVersion =>
        typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0";

    // Configured needs a chat endpoint (unless the model is disabled) plus, for
    // remote retrieval, a search endpoint. Local retrieval always has the catalog
    // fallback, so it needs nothing beyond the above.
    private static bool Configured(PluginConfiguration c) =>
        (!c.UseModel || !string.IsNullOrWhiteSpace(c.ChatEndpointUrl))
        && (!string.Equals(c.RetrievalMode, "remote", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(c.SearchEndpointUrl));

    private static readonly string[] ClientScriptParts =
    [
        "Jellyfin.Plugin.StreamHub.Features.AiSearch.Web.ai-search.js",
        "Jellyfin.Plugin.StreamHub.Features.AiSearch.Web.ai-search-styles.js",
        "Jellyfin.Plugin.StreamHub.Features.AiSearch.Web.ai-search-panel.js",
        "Jellyfin.Plugin.StreamHub.Features.AiSearch.Web.ai-search-results.js",
        "Jellyfin.Plugin.StreamHub.Features.AiSearch.Web.ai-search-row.js"
    ];

    /// <summary>Serves the injected web-client script (no auth; contains no secrets).</summary>
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    public ActionResult ClientScript()
    {
        // The injected <script> tag is unversioned, so tell browsers to revalidate;
        // otherwise a stale cached copy survives plugin updates.
        Response.Headers["Cache-Control"] = "no-cache, must-revalidate";
        var asm = GetType().Assembly;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("(function () {");
        sb.AppendLine("    'use strict';");
        sb.AppendLine("    if (window.__aiSearchLoaded) { return; }");
        sb.AppendLine("    window.__aiSearchLoaded = true;");
        foreach (var resourceName in ClientScriptParts)
        {
            using var stream = asm.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                return NotFound();
            }

            using var reader = new StreamReader(stream);
            sb.AppendLine(reader.ReadToEnd());
        }

        sb.AppendLine("})();");
        return Content(sb.ToString(), "application/javascript; charset=utf-8");
    }

    /// <summary>
    /// Lightweight status endpoint so the client knows which of its features
    /// apply: the AI popup (hidden in native-search-only mode) and the AI
    /// Search row on Jellyfin's search page.
    /// </summary>
    [HttpGet("Health")]
    [AllowAnonymous]
    public ActionResult Health()
    {
        var c = Config;
        return Ok(new
        {
            enabled = c.Enabled,
            configured = Configured(c),
            popup = !c.NativeSearchOnly,
            language = string.IsNullOrWhiteSpace(c.UiLanguage) ? "auto" : c.UiLanguage.Trim().ToLowerInvariant(),
            aiRow = c.Enabled && c.SemanticSearchEnabled && c.ShowAiSearchRow,
            explain = c.ExplainAiMatches && c.UseModel && !string.IsNullOrWhiteSpace(c.ChatEndpointUrl),
            mode = IsRemoteRetrieval ? "remote" : "local",
            model = c.Model,
            maxResults = c.MaxResults
        });
    }

    /// <summary>
    /// Loads a cold retrieval backend ahead of the user's query. The client
    /// calls it when the search page or the AI popup opens; it returns at once
    /// and does nothing when the backend was used in the last few minutes.
    /// </summary>
    [HttpPost("Warmup")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    public ActionResult Warmup()
    {
        return Ok(new { started = _warmer.Touch(Config) });
    }

    /// <summary>Proxies the model-alias list for the admin config dropdown (admin only; only the config page calls this).</summary>
    [HttpGet("Models")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    public async Task<ActionResult> Models(CancellationToken cancellationToken)
    {
        if (!User.IsInRole("Administrator"))
        {
            return Forbid();
        }

        var c = Config;
        Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        var url = !string.IsNullOrWhiteSpace(c.ModelsEndpointUrl)
            ? c.ModelsEndpointUrl.Trim()
            : c.GetEffectiveModelsEndpointUrl();
        return await ListModelsAsync(url, c.ChatApiKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Proxies the embedding-model list for the local-index dropdown (admin only; only the config page calls this).</summary>
    [HttpGet("EmbeddingModels")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    public async Task<ActionResult> EmbeddingModels(CancellationToken cancellationToken)
    {
        if (!User.IsInRole("Administrator"))
        {
            return Forbid();
        }

        var c = Config;
        Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        // A dedicated embedding-models URL when set, otherwise the main models
        // list (the user picks the embedding model from all of them).
        var url = !string.IsNullOrWhiteSpace(c.EmbeddingModelsEndpointUrl)
            ? c.EmbeddingModelsEndpointUrl.Trim()
            : c.GetEffectiveModelsEndpointUrl();
        var key = string.IsNullOrWhiteSpace(c.EmbeddingApiKey) ? c.ChatApiKey : c.EmbeddingApiKey;
        return await ListModelsAsync(url, key, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ActionResult> ListModelsAsync(string endpointUrl, string apiKey, CancellationToken cancellationToken)
    {
        var effectiveUrl = !string.IsNullOrWhiteSpace(endpointUrl)
            ? endpointUrl.Trim()
            : Config.GetEffectiveModelsEndpointUrl();

        var isOmniRoute = string.Equals(Config.ChatProvider, "omniroute", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(effectiveUrl) && effectiveUrl.Contains("20128", StringComparison.OrdinalIgnoreCase));

        var ids = new List<string>();

        if (!string.IsNullOrWhiteSpace(effectiveUrl))
        {
            var candidateUrls = new List<string> { effectiveUrl };
            if (effectiveUrl.Contains("omniroute", StringComparison.OrdinalIgnoreCase))
            {
                candidateUrls.Add(effectiveUrl.Replace("omniroute", "127.0.0.1", StringComparison.OrdinalIgnoreCase));
            }

            try
            {
                using var client = CreateClient(Config, apiKey);
                client.Timeout = TimeSpan.FromSeconds(10);
                if (isOmniRoute)
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("X-Session-Source", "jellyfin-ai-search");
                }

                foreach (var targetUrl in candidateUrls)
                {
                    try
                    {
                        using var resp = await client.GetAsync(targetUrl, cancellationToken).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                            var remoteIds = ExtractModelIds(body);
                            foreach (var rid in remoteIds)
                            {
                                if (!ids.Contains(rid, StringComparer.OrdinalIgnoreCase))
                                {
                                    ids.Add(rid);
                                }
                            }
                            break;
                        }
                        else
                        {
                            _logger.LogWarning("AiSearch: remote models endpoint {Url} returned status {StatusCode}", targetUrl, resp.StatusCode);
                        }
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogDebug(ex, "AiSearch: failed to reach models endpoint {Url}, trying fallback candidate if available", targetUrl);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AiSearch: failed to list remote models from {Url}", effectiveUrl);
            }
        }

        if (ids.Count > 0)
        {
            // Dynamically group auto-routers and cascades to the top if provided by the remote server
            var sortedIds = isOmniRoute
                ? ids.OrderByDescending(id => id.StartsWith("auto/", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(id => id.Contains("cascade", StringComparison.OrdinalIgnoreCase))
                    .ToList()
                : ids;

            return Ok(new { data = sortedIds.Select(id => new { id }) });
        }

        return Ok(new { data = Array.Empty<object>() });
    }

    /// <summary>
    /// Normalizes the various shapes providers use for a models listing
    /// (OpenAI's {data:[{id}]}, a bare array, or Ollama-style {models:[{name|model}]})
    /// into a flat list of model id strings.
    /// </summary>
    private static List<string> ExtractModelIds(string body)
    {
        var ids = new List<string>();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var items = root.ValueKind switch
        {
            JsonValueKind.Array => root,
            JsonValueKind.Object when root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array => data,
            JsonValueKind.Object when root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array => models,
            _ => default
        };

        if (items.ValueKind != JsonValueKind.Array)
        {
            return ids;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                ids.Add(item.GetString()!);
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = TryGetString(item, "id") ?? TryGetString(item, "name") ?? TryGetString(item, "model");
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private static string? TryGetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
