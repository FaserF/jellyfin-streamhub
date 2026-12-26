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
    /// <summary>Returns the authenticated user's recent searches, newest first.</summary>
    [HttpGet("History")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    [AiPopupEndpoint]
    public ActionResult History()
    {
        var userId = GetUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        // Project to lowercase-keyed anonymous objects: Jellyfin serializes real
        // classes as PascalCase, but the web client reads camelCase (h.mode,
        // it.itemId, ...), matching the Recommend results shape.
        var entries = _history.Load(userId).Select(e => new
        {
            id = e.Id,
            at = e.At,
            prompt = e.Prompt,
            answer = e.Answer,
            mode = e.Mode,
            count = e.Count,
            items = ToResults(e.Items)
        });
        return Ok(new { entries });
    }

    /// <summary>Deletes one history entry, or clears all when no id is given.</summary>
    [HttpDelete("History")]
    [HttpDelete("History/{id}")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    [AiPopupEndpoint]
    public ActionResult DeleteHistory(string? id = null)
    {
        var userId = GetUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        _history.Delete(userId, id);
        return Ok(new { });
    }

    /// <summary>Saves a set of movies as a private playlist for the authenticated user.</summary>
    [HttpPost("Playlist")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    [AiPopupEndpoint]
    public async Task<ActionResult> Playlist([FromBody] PlaylistRequest request)
    {
        var userId = GetUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            return Unauthorized();
        }

        var rawIds = ParseGuids(request?.ItemIds).Distinct().ToList();
        var ids = rawIds
            .Select(id => _libraryManager.GetItemById(id))
            .Where(item => item is not null && item.IsVisibleStandalone(user))
            .Select(item => item!.Id)
            .ToList();
        if (ids.Count == 0)
        {
            return BadRequest(new { error = "No valid items." });
        }

        var name = string.IsNullOrWhiteSpace(request?.Name) ? "AI collection" : request!.Name!.Trim();
        try
        {
            var result = await _playlistManager.CreatePlaylist(new PlaylistCreationRequest
            {
                Name = name,
                ItemIdList = ids,
                UserId = userId,
                MediaType = MediaType.Video
            }).ConfigureAwait(false);
            return Ok(new { id = result.Id, name });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiSearch: could not create playlist.");
            return StatusCode(502, new { error = "Could not create playlist." });
        }
    }

    private void RecordHistory(Guid userId, string conversationId, string prompt, string mode, string answer, List<HistoryItem> items)
    {
        if (userId == Guid.Empty || items.Count == 0)
        {
            return;
        }

        try
        {
            _history.Add(userId, new HistoryEntry
            {
                // The entry id doubles as the conversation id sent to the platform,
                // so "see more" follow-ups (which append to this entry) share it.
                Id = string.IsNullOrEmpty(conversationId) ? Guid.NewGuid().ToString("N") : conversationId,
                At = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Prompt = prompt,
                Answer = answer,
                Mode = mode,
                Count = items.Count,
                Items = items
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiSearch: could not record history.");
        }
    }

    private void AppendHistory(Guid userId, string prompt, string mode, List<HistoryItem> items)
    {
        if (userId == Guid.Empty || items.Count == 0)
        {
            return;
        }

        try
        {
            _history.AppendToLatest(userId, prompt, mode, items);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiSearch: could not append to history.");
        }
    }

    // Cheap early-out when logging is off, then never let a logging failure
    // break the response that already succeeded.
    private void EnqueueAiSearchLog(DateTime requestStartedAt, long durationMs, string prompt, string mode, string? answer, List<HistoryItem> items)
    {
        if (!Config.LogSearches)
        {
            return;
        }

        try
        {
            var entry = new SearchLogEntry
            {
                Timestamp = requestStartedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                Kind = "ai",
                Endpoint = HttpContext.Request.Path.Value ?? string.Empty,
                Method = HttpContext.Request.Method,
                StatusCode = StatusCodes.Status200OK,
                DurationMs = durationMs,
                SearchTerm = prompt,
                Mode = mode,
                Answer = answer,
                ResultCount = items.Count,
                TotalRecordCount = null
            };

            SearchLogEntryBuilder.ApplyRequest(entry, HttpContext, _userManager, _libraryManager);
            entry.Results = SearchLogEntryBuilder.FromHistoryItems(items, _libraryManager);
            entry.ResultsLogged = entry.Results.Count;

            _searchLog.Enqueue(entry);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiSearch: could not build a search log entry.");
        }
    }

    // Tolerant parse of {"questions":[{"label","options":[...]}]} into camelCase
    // anonymous objects, capped to keep the UI compact. Options may arrive as
    // plain strings or as {value/label} objects; both are flattened to strings.
    private static object[] ParseInterview(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return Array.Empty<object>();
        }

        var text = content.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var nl = text.IndexOf('\n');
            if (nl >= 0)
            {
                text = text[(nl + 1)..];
            }

            if (text.EndsWith("```", StringComparison.Ordinal))
            {
                text = text[..^3];
            }
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return Array.Empty<object>();
        }

        try
        {
            using var doc = JsonDocument.Parse(text.Substring(start, end - start + 1));
            if (!doc.RootElement.TryGetProperty("questions", out var qs) || qs.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<object>();
            }

            var questions = new List<object>();
            foreach (var q in qs.EnumerateArray())
            {
                var label = GetString(q, "label")?.Trim();
                if (string.IsNullOrEmpty(label) || !q.TryGetProperty("options", out var opts) || opts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var options = new List<string>();
                foreach (var opt in opts.EnumerateArray())
                {
                    var value = opt.ValueKind == JsonValueKind.String ? opt.GetString() : GetString(opt, "label") ?? GetString(opt, "value");
                    value = value?.Trim();
                    if (!string.IsNullOrEmpty(value) && !options.Contains(value))
                    {
                        options.Add(value);
                    }

                    if (options.Count >= 5)
                    {
                        break;
                    }
                }

                if (options.Count >= 2)
                {
                    questions.Add(new { label, options });
                }

                if (questions.Count >= 3)
                {
                    break;
                }
            }

            return questions.ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<object>();
        }
    }

    // Models often wrap a "plain text" answer in JSON or code fences despite
    // instructions; unwrap {"summary": "..."} and strip fences so the stored
    // profile is clean prose.
    private static string CleanProfileText(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var nl = text.IndexOf('\n');
            if (nl >= 0)
            {
                text = text[(nl + 1)..];
            }

            if (text.EndsWith("```", StringComparison.Ordinal))
            {
                text = text[..^3];
            }

            text = text.Trim();
        }

        if (text.StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                foreach (var key in new[] { "summary", "profile", "text", "taste" })
                {
                    if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                    {
                        return v.GetString()!.Trim();
                    }
                }
            }
            catch (JsonException)
            {
                // Not JSON after all, fall through and use the raw text.
            }
        }

        return text;
    }

    private static object[] ToResults(List<HistoryItem> items) =>
        items.Select(i => (object)new { itemId = i.ItemId, title = i.Title, year = i.Year, reason = i.Reason }).ToArray();

    private static HashSet<Guid> ParseGuids(string[]? ids)
    {
        var set = new HashSet<Guid>();
        if (ids is null)
        {
            return set;
        }

        foreach (var id in ids)
        {
            if (Guid.TryParse(id, out var g))
            {
                set.Add(g);
            }
        }

        return set;
    }

    private Guid GetUserId()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var g) ? g : Guid.Empty;
    }

    private HttpClient CreateClient(PluginConfiguration c, string key)
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(c.TimeoutSeconds, 5, 120));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string TitleYear(BaseItem item) =>
        item.ProductionYear is > 0 ? item.Name + " (" + item.ProductionYear + ")" : item.Name;

    // The user's view of a scope, loaded only by the paths that need it.
    private sealed class LibraryView
    {
        public LibraryView(IReadOnlyList<BaseItem> all) => All = all;

        public IReadOnlyList<BaseItem> All { get; }

        public List<BaseItem> Pool { get; } = new();

        public List<string> Favorites { get; } = new();

        public List<string> Watched { get; } = new();
    }

    // Episodes read better as "Series, S02E05, Title" than a bare episode name.
    private static string? DisplayTitle(BaseItem item) =>
        item is Episode episode ? DocumentBuilder.EpisodeLabel(episode) : item.Name;
}
