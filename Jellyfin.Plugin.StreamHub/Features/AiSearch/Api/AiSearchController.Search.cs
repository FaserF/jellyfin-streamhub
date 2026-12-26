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

public partial class AiSearchController
{
    /// <summary>GET compatibility alias for SmartHome Launcher clients calling /AiSearch/Search.</summary>
    [HttpGet("Search")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    public Task<ActionResult> SearchGet(
        [FromQuery] string query = "",
        [FromQuery] int limit = 24,
        [FromQuery] string scope = "movies",
        CancellationToken cancellationToken = default)
    {
        return Recommend(new RecommendRequest
        {
            Prompt = query,
            MaxResults = Math.Clamp(limit, 1, 50),
            Scope = scope,
            Mode = "normal"
        }, cancellationToken);
    }

    private async Task<List<BaseItem>?> SemanticCandidatesAsync(
        PluginConfiguration c,
        string prompt,
        Jellyfin.Database.Implementations.Entities.User user,
        BaseItemKind[] scopeKinds,
        bool includeWatched,
        HashSet<Guid> exclude,
        bool isTv,
        CancellationToken cancellationToken)
    {
        var maxRetrieve = Math.Clamp(c.MaxRetrieve, 1, 200);

        // Over-fetch so watched/visibility filtering still leaves enough.
        HashSet<Guid>? allowedIds = null;
        var take = maxRetrieve * 3;
        if (isTv)
        {
            // Episode-dense libraries dilute global ranking; widen the net.
            take = maxRetrieve * 6;

            // If the query names a series we hold, disambiguate within that
            // series' episodes instead of across the whole library.
            var series = DetectSeries(prompt, _libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Recursive = true,
                DtoOptions = new DtoOptions(false)
            }));
            if (series is not null)
            {
                allowedIds = new HashSet<Guid>(_libraryManager.GetItemIds(new InternalItemsQuery(user)
                {
                    AncestorIds = new[] { series.Id },
                    IncludeItemTypes = new[] { BaseItemKind.Episode },
                    Recursive = true,
                    IsVirtualItem = false
                }))
                {
                    series.Id
                };
                take = Math.Max(maxRetrieve, allowedIds.Count);
            }
        }

        var ids = await _semanticRetriever.TryRetrieveAsync(c, prompt, take, allowedIds, cancellationToken).ConfigureAwait(false);
        if (ids is null)
        {
            return null;
        }

        return PickVisible(ids, user, scopeKinds, includeWatched, exclude, maxRetrieve);
    }

    // Finds the library series whose name appears verbatim (case-insensitive) in
    // the query, preferring the longest such name so "Star Trek: TNG" beats
    // "Star Trek". Returns null when the query names no held series.
    private static BaseItem? DetectSeries(string prompt, IReadOnlyList<BaseItem> seriesList)
    {
        var q = prompt.ToLowerInvariant();
        BaseItem? best = null;
        var bestLen = 0;
        foreach (var item in seriesList)
        {
            if (item is not Series || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length < 3)
            {
                continue;
            }

            if (item.Name.Length > bestLen && q.Contains(item.Name.ToLowerInvariant(), StringComparison.Ordinal))
            {
                best = item;
                bestLen = item.Name.Length;
            }
        }

        return best;
    }

    // Remote retrieval: a search endpoint returns ranked itemIds for the query; we
    // map them back to the user's own library items (enforcing per-user visibility)
    // and let the model pick locally, the same flow as the local index, different
    // source. Returns null on any failure so the caller falls back to a catalog slice.
    private async Task<List<BaseItem>?> RemoteSearchAsync(
        PluginConfiguration c,
        string prompt,
        Jellyfin.Database.Implementations.Entities.User user,
        BaseItemKind[] scopeKinds,
        bool includeWatched,
        HashSet<Guid> exclude,
        bool isTv,
        Guid userId,
        string userName,
        CancellationToken cancellationToken)
    {
        var maxRetrieve = Math.Clamp(c.MaxRetrieve, 1, 200);
        var payload = new
        {
            query = prompt,
            scope = isTv ? "tv" : "movies",
            // Over-fetch so per-user visibility + watched filtering still leave enough.
            maxResults = maxRetrieve * 3,
            includeWatched,
            excludeItemIds = exclude.Select(g => g.ToString("N")).ToArray(),
            user = new { id = userId.ToString("N"), name = userName },
            client = new { name = "jellyfin-ai-search", version = ClientVersion }
        };

        var response = await _remoteSearchClient
            .SearchAsync(c.SearchEndpointUrl, c.SearchApiKey, c.TimeoutSeconds, payload, cancellationToken)
            .ConfigureAwait(false);
        if (response.Error is not null)
        {
            _logger.LogWarning("AiSearch: search endpoint call failed: {Error}", response.Error);
        }

        return response.Results is null
            ? null
            : PickVisible(response.Results.Select(r => r.ItemId), user, scopeKinds, includeWatched, exclude, maxRetrieve);
    }

    // Model disabled: the retrieved candidates, already ranked by relevance, are
    // the results. No model call, no per-result reason, no answer summary.
    private ActionResult RetrievalOnly(List<BaseItem> candidates, int maxResults, Guid userId, string historyPrompt, string mode, bool record, string conversationId, DateTime requestStartedAt, Stopwatch requestStopwatch)
    {
        var items = new List<HistoryItem>();
        foreach (var item in candidates)
        {
            items.Add(new HistoryItem
            {
                ItemId = item.Id.ToString("N"),
                Title = DisplayTitle(item),
                Year = item.ProductionYear,
                Reason = null
            });
            if (items.Count >= maxResults)
            {
                break;
            }
        }

        if (record)
        {
            RecordHistory(userId, conversationId, historyPrompt, mode, string.Empty, items);
        }
        else
        {
            AppendHistory(userId, historyPrompt, mode, items);
        }

        EnqueueAiSearchLog(requestStartedAt, requestStopwatch.ElapsedMilliseconds, historyPrompt, mode, null, items);
        return Ok(new { answer = (string?)null, model = (string?)null, usedProfile = false, results = ToResults(items) });
    }

    // --- The model call: candidate list in, chosen recommendations out. ---
    private async Task<ActionResult> RunRecommendation(
        PluginConfiguration c, string prompt, string locale, int maxResults, List<CandidateMovie> candidates, List<string> favorites, List<string> watched, bool usedSemantic, Guid userId, string historyPrompt, string mode, bool record, string conversationId, string? tasteProfile, DateTime requestStartedAt, Stopwatch requestStopwatch, CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return Ok(new { answer = "Your movie library looks empty.", model = c.Model, usedProfile = false, results = Array.Empty<object>() });
        }

        // Cast + synopsis only with semantic retrieval: ~40 rich lines help the
        // model judge fit, while hundreds of them would explode the token count.
        var lovedRatings = _ratingStore.GetTopRated(userId, minStars: 4).Select(r => r.Title ?? r.ItemId).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        var dislikedRatings = _ratingStore.GetLowRated(userId, maxStars: 2).Select(r => r.Title ?? r.ItemId).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        var messages = PromptBuilder.BuildMessages(
            prompt,
            locale,
            maxResults,
            candidates,
            favorites,
            watched,
            includeDetails: usedSemantic,
            synopsisLength: c.SynopsisMaxLength,
            tasteProfile: tasteProfile,
            lovedRatings: lovedRatings,
            dislikedRatings: dislikedRatings);

        string content;
        try
        {
            content = await _directChat.CompleteAsync(c, c.ChatEndpointUrl, c.ChatApiKey, c.Model, messages, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException)
        {
            return StatusCode(504, new { error = "AI service timed out." });
        }
        catch (DirectChatException ex)
        {
            _logger.LogWarning("AiSearch: direct model call failed: {Message}", ex.Message);
            return StatusCode(502, new { error = "AI service error." });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiSearch: direct model call failed.");
            return StatusCode(502, new { error = "AI service unavailable." });
        }

        var parsed = ModelResponseParser.Parse(content);
        if (parsed is null)
        {
            return StatusCode(502, new { error = "Could not understand the AI response." });
        }

        var items = new List<HistoryItem>();
        foreach (var rec in parsed.Recommendations)
        {
            if (rec.Index < 0 || rec.Index >= candidates.Count)
            {
                continue;
            }

            var item = candidates[rec.Index].Item;
            items.Add(new HistoryItem
            {
                ItemId = item.Id.ToString("N"),
                Title = DisplayTitle(item),
                Year = item.ProductionYear,
                Reason = rec.Reason
            });
            if (items.Count >= maxResults)
            {
                break;
            }
        }

        if (record)
        {
            RecordHistory(userId, conversationId, historyPrompt, mode, parsed.Answer ?? string.Empty, items);
        }
        else
        {
            AppendHistory(userId, historyPrompt, mode, items);
        }

        EnqueueAiSearchLog(requestStartedAt, requestStopwatch.ElapsedMilliseconds, historyPrompt, mode, parsed.Answer, items);

        var usedProfile = favorites.Count > 0 || watched.Count > 0 || !string.IsNullOrWhiteSpace(tasteProfile);
        return Ok(new { answer = parsed.Answer, model = c.Model, usedProfile, results = ToResults(items) });
    }

    /// <summary>
    /// Returns a few model-generated multiple-choice questions tailored to the
    /// caller's initial prompt, for the "Help me choose" flow. Degrades to an
    /// empty list (client falls back to its generic questions) when disabled,
    /// nothing is configured, no prompt is given, or the model fails.
    /// </summary>
    [HttpPost("Interview")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    [AiPopupEndpoint]
    public async Task<ActionResult> Interview([FromBody] InterviewRequest request, CancellationToken cancellationToken)
    {
        var c = Config;
        // "Help me choose" asks the chat model for questions tailored to the typed
        // prompt. Needs the chat endpoint and the model enabled; when disabled,
        // unconfigured, or the prompt is empty it degrades to the generic quiz.
        if (!c.Enabled || !c.UseModel || !Configured(c) || request is null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Ok(new { questions = Array.Empty<object>() });
        }

        var userId = GetUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var locale = c.ResolveLocale(request.Locale);
        var messages = PromptBuilder.BuildInterviewMessages(request.Prompt!.Trim(), locale);
        // Interview is a small request; an optional cheaper model can serve it (defaults to Model).
        var interviewModel = string.IsNullOrWhiteSpace(c.InterviewModel) ? c.Model : c.InterviewModel;

        string content;
        try
        {
            content = await _directChat.CompleteAsync(c, c.ChatEndpointUrl, c.ChatApiKey, interviewModel, messages, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiSearch: interview generation failed.");
            return Ok(new { questions = Array.Empty<object>() });
        }

        return Ok(new { questions = ParseInterview(content) });
    }
}
