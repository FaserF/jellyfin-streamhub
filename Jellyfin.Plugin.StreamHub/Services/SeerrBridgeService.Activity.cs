using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public partial class SeerrBridgeService
{
    /// <summary>
    /// Fetches recent Seerr user activity timestamps keyed by Jellyfin user ID (or username fallback),
    /// combining <c>/api/v1/user?take=100</c> (<c>updatedAt</c>) and <c>/api/v1/request?take=100&amp;filter=all</c> (<c>createdAt</c>).
    /// </summary>
    public async Task<Dictionary<string, DateTimeOffset>> GetSeerrUserActivityMapAsync(
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        var activity = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return activity;
        }

        var seerrUserIdToKey = new Dictionary<int, string>();
        await FetchSeerrUsersActivityAsync(config, activity, seerrUserIdToKey, cancellationToken).ConfigureAwait(false);
        await FetchSeerrRequestsActivityAsync(config, activity, seerrUserIdToKey, cancellationToken).ConfigureAwait(false);
        return activity;
    }

    private async Task FetchSeerrUsersActivityAsync(
        PluginConfiguration config,
        Dictionary<string, DateTimeOffset> activity,
        Dictionary<int, string> seerrUserIdToKey,
        CancellationToken cancellationToken)
    {
        try
        {
            using var resp = await SendSeerrRequestAsync(
                baseUrl => new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/user?take=100"),
                config,
                cancellationToken).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode)
            {
                return;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var u in results.EnumerateArray())
            {
                var jfId = ReadString(u, "jellyfinUserId");
                var jfName = ReadString(u, "jellyfinUsername") ?? ReadString(u, "username");
                var key = !string.IsNullOrWhiteSpace(jfId) ? jfId : jfName;
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (u.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var seerrId))
                {
                    seerrUserIdToKey[seerrId] = key;
                }

                var updated = ReadTimestamp(u, "updatedAt");
                if (updated.HasValue)
                {
                    UpdateMax(activity, key, updated.Value);
                    if (!string.IsNullOrWhiteSpace(jfName) && !string.Equals(jfName, key, StringComparison.OrdinalIgnoreCase))
                    {
                        UpdateMax(activity, jfName, updated.Value);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch Seerr user activity timestamps.");
        }
    }

    private async Task FetchSeerrRequestsActivityAsync(
        PluginConfiguration config,
        Dictionary<string, DateTimeOffset> activity,
        IReadOnlyDictionary<int, string> seerrUserIdToKey,
        CancellationToken cancellationToken)
    {
        try
        {
            using var resp = await SendSeerrRequestAsync(
                baseUrl => new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/request?take=100&filter=all"),
                config,
                cancellationToken).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode)
            {
                return;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var r in results.EnumerateArray())
            {
                var created = ReadTimestamp(r, "createdAt");
                if (!created.HasValue || !r.TryGetProperty("requestedBy", out var reqBy) || reqBy.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var jfId = ReadString(reqBy, "jellyfinUserId");
                var jfName = ReadString(reqBy, "jellyfinUsername") ?? ReadString(reqBy, "username");
                if (string.IsNullOrWhiteSpace(jfId) && reqBy.TryGetProperty("id", out var rid) && rid.TryGetInt32(out var seerrId))
                {
                    seerrUserIdToKey.TryGetValue(seerrId, out jfId);
                }

                if (!string.IsNullOrWhiteSpace(jfId))
                {
                    UpdateMax(activity, jfId, created.Value);
                }

                if (!string.IsNullOrWhiteSpace(jfName))
                {
                    UpdateMax(activity, jfName, created.Value);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch Seerr request activity timestamps.");
        }
    }

    private static void UpdateMax(Dictionary<string, DateTimeOffset> map, string key, DateTimeOffset stamp)
    {
        if (!map.TryGetValue(key, out var existing) || stamp > existing)
        {
            map[key] = stamp;
        }
    }

    private static string? ReadString(JsonElement el, string propName)
        => el.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim()
            : null;

    private static DateTimeOffset? ReadTimestamp(JsonElement el, string propName)
    {
        var raw = ReadString(el, propName);
        return !string.IsNullOrWhiteSpace(raw) && DateTimeOffset.TryParse(raw, out var dto)
            ? dto.ToUniversalTime()
            : null;
    }
}
