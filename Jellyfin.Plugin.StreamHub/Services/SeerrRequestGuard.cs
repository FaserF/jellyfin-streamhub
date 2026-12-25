using System.Text.Json;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Protects media with active or completed Seerr requests from automated hygiene deletion,
/// and records every hygiene removal in a JSONL tombstone log for audit/restore.
/// </summary>
internal static class SeerrRequestGuard
{
    private static readonly object CacheLock = new();
    private static DateTime _cacheExpiresUtc = DateTime.MinValue;
    private static HashSet<string> _cachedTmdbIds = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _cachedTvdbIds = new(StringComparer.OrdinalIgnoreCase);

    internal sealed record TombstoneEntry(
        DateTime TimestampUtc,
        string Path,
        string Reason,
        string? TmdbId,
        string? TvdbId,
        string? ImdbId,
        string? AniListId);

    internal static async Task<(HashSet<string> TmdbIds, HashSet<string> TvdbIds)> LoadRequestedIdsAsync(
        PluginConfiguration config,
        HttpClient httpClient,
        ILogger logger,
        CancellationToken cancellationToken,
        bool forceRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        lock (CacheLock)
        {
            if (!forceRefresh && DateTime.UtcNow < _cacheExpiresUtc)
            {
                return (new HashSet<string>(_cachedTmdbIds, StringComparer.OrdinalIgnoreCase),
                    new HashSet<string>(_cachedTvdbIds, StringComparer.OrdinalIgnoreCase));
            }
        }

        var tmdb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tvdb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var candidates = SeerrBridgeService.ResolveSeerrCandidateBaseUrls(config.SeerrUrl);
            if (candidates.Count == 0)
            {
                return (tmdb, tvdb);
            }

            string? workingBaseUrl = null;
            var skip = 0;
            const int take = 100;
            for (var page = 0; page < 20; page++)
            {
                HttpResponseMessage? resp = null;
                var basesToTry = workingBaseUrl != null ? new[] { workingBaseUrl } : candidates.ToArray();
                foreach (var candidate in basesToTry)
                {
                    var url = $"{candidate}/api/v1/request?take={take}&skip={skip}&filter=all";
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.Add("X-Api-Key", config.SeerrApiKey.Trim());
                        var attempt = await httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
                        if (attempt.IsSuccessStatusCode)
                        {
                            workingBaseUrl = candidate;
                            resp = attempt;
                            break;
                        }

                        logger.LogDebug("SeerrRequestGuard received HTTP {Status} from {Url}", attempt.StatusCode, url);
                        attempt.Dispose();
                    }
                    catch (HttpRequestException ex) when (workingBaseUrl == null && candidate != basesToTry[^1])
                    {
                        logger.LogDebug(ex, "SeerrRequestGuard retrying fallback host after failure on {Url}", url);
                    }
                }

                if (resp == null)
                {
                    break;
                }

                using (resp)
                {

                var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    break;
                }

                var count = 0;
                foreach (var entry in results.EnumerateArray())
                {
                    count++;
                    // Status 3 = declined in Seerr/Overseerr
                    var reqStatus = entry.TryGetProperty("status", out var stProp) && stProp.ValueKind == JsonValueKind.Number
                        ? stProp.GetInt32()
                        : 0;
                    if (reqStatus == 3)
                    {
                        continue;
                    }

                    if (!entry.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (media.TryGetProperty("tmdbId", out var tmdbProp) && tmdbProp.ValueKind == JsonValueKind.Number)
                    {
                        tmdb.Add(tmdbProp.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }

                    if (media.TryGetProperty("tvdbId", out var tvdbProp) && tvdbProp.ValueKind == JsonValueKind.Number)
                    {
                        tvdb.Add(tvdbProp.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }

                if (count < take)
                {
                    break;
                }

                skip += take;
                }
            }

            lock (CacheLock)
            {
                _cachedTmdbIds = new HashSet<string>(tmdb, StringComparer.OrdinalIgnoreCase);
                _cachedTvdbIds = new HashSet<string>(tvdb, StringComparer.OrdinalIgnoreCase);
                _cacheExpiresUtc = DateTime.UtcNow.AddMinutes(10);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var backoffMinutes = Math.Clamp(Plugin.Instance?.Configuration?.SeerrBackoffMinutes ?? 5, 1, 120);
            lock (CacheLock)
            {
                _cacheExpiresUtc = DateTime.UtcNow.AddMinutes(backoffMinutes);
            }

            logger.LogInformation("SeerrRequestGuard could not reach Seerr ({Message}); keeping existing cache and backing off for {Minutes}m.", ex.Message, backoffMinutes);
        }

        return (tmdb, tvdb);
    }

    internal static bool IsProtected(
        CanonicalTvRootHelper.SeriesIds? ids,
        bool allowDeleteRequestedMedia,
        IReadOnlySet<string> protectedTmdbIds,
        IReadOnlySet<string> protectedTvdbIds)
    {
        if (allowDeleteRequestedMedia || ids is null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(ids.TmdbId) && protectedTmdbIds.Contains(ids.TmdbId.Trim()))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(ids.TvdbId) && protectedTvdbIds.Contains(ids.TvdbId.Trim());
    }

    internal static string ResolveDataDir()
        => Plugin.Instance?.DataFolderPath is { Length: > 0 } p
            ? p
            : Path.Combine("/config/data/plugins/configurations", "StreamHub");

    internal static bool ShouldSkipTrendingMinYear(bool requiresYearCheck, bool isSubscribed, int? resolvedYear, int minYear)
        => requiresYearCheck && !isSubscribed && (resolvedYear == null || (resolvedYear.Value > 0 && resolvedYear.Value < minYear));

    /// <summary>
    /// Returns true when <paramref name="folderPathOrName"/> matches any slug in <paramref name="subscribedShowsCsv"/>
    /// (stripping trailing year and numeric Consumet ID suffixes), protecting subscribed shows even if Seerr is unreachable.
    /// </summary>
    internal static bool IsSubscribedFolder(string? folderPathOrName, string? subscribedShowsCsv)
    {
        if (string.IsNullOrWhiteSpace(folderPathOrName) || string.IsNullOrWhiteSpace(subscribedShowsCsv))
        {
            return false;
        }

        var folderName = Path.GetFileName(folderPathOrName.TrimEnd('/', '\\'));
        var normFolder = NormalizeMatchKey(System.Text.RegularExpressions.Regex.Replace(folderName, @"\s*\(\d{4}\)\s*$", string.Empty));
        if (normFolder.Length < 3)
        {
            return false;
        }

        foreach (var rawSlug in subscribedShowsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var baseSlug = System.Text.RegularExpressions.Regex.Replace(rawSlug, @"-\d+$", string.Empty);
            var normSlug = NormalizeMatchKey(baseSlug);
            if (normSlug.Length >= 3 && string.Equals(normFolder, normSlug, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeMatchKey(string value)
        => System.Text.RegularExpressions.Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);

    internal static void AppendTombstone(
        string dataDir,
        string path,
        string reason,
        CanonicalTvRootHelper.SeriesIds? ids)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var tombstonePath = Path.Combine(dataDir, "hygiene-tombstones.jsonl");
            var entry = new TombstoneEntry(
                DateTime.UtcNow,
                path,
                reason,
                ids?.TmdbId,
                ids?.TvdbId,
                ids?.ImdbId,
                ids?.AniListId);
            File.AppendAllText(tombstonePath, JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch (IOException)
        {
            // Non-fatal audit log write failure
        }
    }

    internal static IReadOnlyList<TombstoneEntry> ReadTombstones(string dataDir, int maxEntries = 200)
    {
        var tombstonePath = Path.Combine(dataDir, "hygiene-tombstones.jsonl");
        if (!File.Exists(tombstonePath))
        {
            return Array.Empty<TombstoneEntry>();
        }

        var list = new List<TombstoneEntry>();
        try
        {
            foreach (var line in File.ReadLines(tombstonePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var item = JsonSerializer.Deserialize<TombstoneEntry>(line);
                    if (item is not null) list.Add(item);
                }
                catch (JsonException)
                {
                    // Skip malformed line
                }
            }
        }
        catch (IOException)
        {
            return Array.Empty<TombstoneEntry>();
        }

        return list.TakeLast(Math.Max(1, maxEntries)).ToList();
    }
}
