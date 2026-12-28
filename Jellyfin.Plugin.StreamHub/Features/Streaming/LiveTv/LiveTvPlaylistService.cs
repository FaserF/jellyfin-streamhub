using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.StreamHub.Services;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed record LiveTvChannelEntry(
    string SourceId,
    string Name,
    string StreamUrl,
    string? TvgId,
    string? TvgLogo,
    string GroupTitle,
    string? Country);

public sealed record LiveTvSourceStatus(
    string Id,
    string Name,
    bool Enabled,
    bool RequiresVpn,
    int ChannelCount,
    DateTime? LastUpdatedUtc,
    string? LastError);

/// <summary>
/// Fetches, caches, filters, deduplicates, and merges FMHY Live TV / IPTV M3U8 playlists
/// and Vavoo JSON channel lists through StreamHub's unified SafeHttp &amp; VPN layer.
/// </summary>
public sealed class LiveTvPlaylistService(SafeHttp http, ILogger<LiveTvPlaylistService> logger)
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
    private static readonly Regex AttrRx = new(@"([a-z0-9-]+)\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    private static readonly Dictionary<string, (Uri Url, bool IsJson)> SourceEndpoints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iptv-org-de"] = (new("https://iptv-org.github.io/iptv/countries/de.m3u"), false),
        ["iptv-org-deu"] = (new("https://iptv-org.github.io/iptv/languages/deu.m3u"), false),
        ["free-tv"] = (new("https://raw.githubusercontent.com/Free-TV/IPTV/master/playlist.m3u8"), false),
        ["kodinerds"] = (new("https://raw.githubusercontent.com/jnk22/kodinerds-iptv/master/iptv/kodi/kodi_tv.m3u"), false),
        ["vavoo"] = (new("https://www2.vavoo.to/live2/index?countries=all&output=json"), true)
    };

    private static readonly Dictionary<string, string[]> CountryAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DE"] = ["de", "ger", "germany", "deutschland"],
        ["AT"] = ["at", "aut", "austria", "österreich", "osterreich"],
        ["CH"] = ["ch", "che", "switzerland", "schweiz"],
        ["US"] = ["us", "usa", "united states"],
        ["GB"] = ["gb", "uk", "united kingdom"]
    };

    private sealed record CachedPlaylist(IReadOnlyList<LiveTvChannelEntry> Channels, string? EpgUrl, DateTime FetchedUtc, string? Error);
    private readonly ConcurrentDictionary<string, CachedPlaylist> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<string> BuildMergedPlaylistAsync(
        StreamingConfiguration config,
        IReadOnlyCollection<string>? sourceFilter = null,
        IReadOnlyCollection<string>? countryFilter = null,
        string? groupFilter = null,
        CancellationToken ct = default)
    {
        StreamingConfigurationMigrator.EnsureMigrated(config);
        var targetIds = ResolveTargetSources(config, sourceFilter);
        var countries = countryFilter is { Count: > 0 }
            ? countryFilter
            : (config.LiveTvCountries ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var epgUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allEntries = new List<LiveTvChannelEntry>();

        foreach (var id in targetIds)
        {
            var cached = await FetchSourceAsync(id, config, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(cached.EpgUrl))
            {
                foreach (var url in cached.EpgUrl.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    epgUrls.Add(url);
                }
            }

            allEntries.AddRange(cached.Channels);
        }

        var filtered = allEntries
            .Where(c => MatchesCountry(c, countries))
            .Where(c => string.IsNullOrWhiteSpace(groupFilter) || c.GroupTitle.Contains(groupFilter, StringComparison.OrdinalIgnoreCase));

        var deduped = DeduplicateChannels(filtered);
        var m3u = FormatM3u(deduped, epgUrls);

        var isUnfiltered = (sourceFilter is null || sourceFilter.Count == 0)
            && (countryFilter is null || countryFilter.Count == 0)
            && string.IsNullOrWhiteSpace(groupFilter);
        if (isUnfiltered && !string.IsNullOrWhiteSpace(config.LiveTvExportPath))
        {
            TryWriteAtomicExport(config.LiveTvExportPath, m3u);
        }

        return m3u;
    }

    public IReadOnlyList<LiveTvSourceStatus> GetStatuses(StreamingConfiguration config)
    {
        StreamingConfigurationMigrator.EnsureMigrated(config);
        return StreamingProviderCatalog.ByKind(StreamingProviderKind.LiveTv)
            .Select(d =>
            {
                _cache.TryGetValue(d.Id, out var cached);
                return new LiveTvSourceStatus(
                    d.Id,
                    d.DisplayName,
                    config.IsProviderEnabled(d.Id),
                    d.RequiresVpn,
                    cached?.Channels.Count ?? 0,
                    cached?.FetchedUtc,
                    cached?.Error);
            })
            .ToArray();
    }

    public async Task<VideoCheck> ProbeSourceAsync(string sourceId, StreamingConfiguration config, CancellationToken ct)
    {
        var result = await FetchSourceAsync(sourceId, config, ct, forceRefresh: true).ConfigureAwait(false);
        return result.Error is null && result.Channels.Count > 0
            ? VideoCheck.Works
            : new VideoCheck(result.Error ?? "no channels returned", result.Error is not null);
    }

    private async Task<CachedPlaylist> FetchSourceAsync(string sourceId, StreamingConfiguration config, CancellationToken ct, bool forceRefresh = false)
    {
        if (!forceRefresh && _cache.TryGetValue(sourceId, out var existing) && DateTime.UtcNow - existing.FetchedUtc < CacheTtl)
        {
            return existing;
        }

        if (!SourceEndpoints.TryGetValue(sourceId, out var endpoint))
        {
            return new CachedPlaylist([], null, DateTime.UtcNow, $"Unknown Live TV source: {sourceId}");
        }

        try
        {
            var body = await http.TextAsync(endpoint.Url, ct, open: true, limit: TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            var (channels, epg) = endpoint.IsJson
                ? (ParseVavooJson(sourceId, body, config.LiveTvVavooProxyUrl), (string?)null)
                : ParseM3u(sourceId, body);
            var entry = new CachedPlaylist(channels, epg, DateTime.UtcNow, null);
            _cache[sourceId] = entry;
            return entry;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to fetch Live TV source {SourceId}", LogSanitizer.Sanitize(sourceId));
            var failed = new CachedPlaylist([], null, DateTime.UtcNow, ex.Message);
            _cache[sourceId] = failed;
            return failed;
        }
    }

    public static (IReadOnlyList<LiveTvChannelEntry> Channels, string? EpgUrl) ParseM3u(string sourceId, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return ([], null);
        }

        string? epgUrl = null;
        var channels = new List<LiveTvChannelEntry>();
        var lines = content.Split('\n');
        string? pendingExtInf = null;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Match m in AttrRx.Matches(line))
                {
                    if (m.Groups[1].Value.Equals("x-tvg-url", StringComparison.OrdinalIgnoreCase)
                        || m.Groups[1].Value.Equals("url-tvg", StringComparison.OrdinalIgnoreCase))
                    {
                        epgUrl = m.Groups[2].Value.Trim();
                    }
                }

                continue;
            }

            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                pendingExtInf = line;
                continue;
            }

            if (line.StartsWith('#') || pendingExtInf is null) continue;
            if (!Uri.TryCreate(line, UriKind.Absolute, out var streamUri) || streamUri.Scheme is not ("https" or "http"))
            {
                pendingExtInf = null;
                continue;
            }

            string? tvgId = null;
            string? tvgLogo = null;
            string? groupTitle = null;
            string? country = null;
            foreach (Match m in AttrRx.Matches(pendingExtInf))
            {
                var k = m.Groups[1].Value.ToLowerInvariant();
                var v = m.Groups[2].Value.Trim();
                if (k == "tvg-id") tvgId = v;
                else if (k == "tvg-logo") tvgLogo = v;
                else if (k == "group-title") groupTitle = v;
                else if (k == "tvg-country") country = v;
            }

            var commaIdx = pendingExtInf.LastIndexOf(',');
            var name = commaIdx >= 0 ? pendingExtInf[(commaIdx + 1)..].Trim() : tvgId ?? streamUri.Host;
            channels.Add(new LiveTvChannelEntry(sourceId, name, streamUri.AbsoluteUri, tvgId, tvgLogo, groupTitle ?? "Live TV", country));
            pendingExtInf = null;
        }

        return (channels, epgUrl);
    }

    public static IReadOnlyList<LiveTvChannelEntry> ParseVavooJson(string sourceId, string json, string? vavooProxyUrl = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var proxyBase = string.IsNullOrWhiteSpace(vavooProxyUrl) ? null : vavooProxyUrl.Trim().TrimEnd('/');
        var channels = new List<LiveTvChannelEntry>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var name = StreamingParsingHelpers.JsonString(el, "name");
            var url = StreamingParsingHelpers.JsonString(el, "url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;

            var group = StreamingParsingHelpers.JsonString(el, "group") ?? "Live TV";
            var finalUrl = proxyBase is not null
                ? $"{proxyBase}/proxy/hls/manifest.m3u8?d={Uri.EscapeDataString(url)}"
                : url;

            channels.Add(new LiveTvChannelEntry(
                sourceId,
                name.Trim(),
                finalUrl,
                StreamingParsingHelpers.JsonString(el, "tvg_id"),
                StreamingParsingHelpers.JsonString(el, "logo"),
                group,
                group));
        }

        return channels;
    }

    public static IReadOnlyList<LiveTvChannelEntry> DeduplicateChannels(IEnumerable<LiveTvChannelEntry> entries)
    {
        var byKey = new Dictionary<string, LiveTvChannelEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var normalizedName = AnimeSourceHelpers.NormalizeTitle(entry.Name);
            var canonicalUrl = UnifiedStreamDeduplicator.CanonicalStreamKey(Uri.TryCreate(entry.StreamUrl, UriKind.Absolute, out var u) ? u : null);
            var schemeLessUrl = canonicalUrl.Replace("https://", "", StringComparison.OrdinalIgnoreCase)
                .Replace("http://", "", StringComparison.OrdinalIgnoreCase);
            var key = $"{normalizedName}|{schemeLessUrl}";
            if (!byKey.TryGetValue(key, out var existing))
            {
                byKey[key] = entry;
                continue;
            }

            if (entry.StreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !existing.StreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                byKey[key] = entry;
            }
        }

        return byKey.Values.OrderBy(c => c.GroupTitle, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] ResolveTargetSources(StreamingConfiguration config, IReadOnlyCollection<string>? sourceFilter)
    {
        var allLive = StreamingProviderCatalog.OrderFor(StreamingProviderKind.LiveTv);
        if (sourceFilter is { Count: > 0 })
        {
            return allLive.Where(id => sourceFilter.Contains(id, StringComparer.OrdinalIgnoreCase)).ToArray();
        }

        return allLive.Where(config.IsProviderEnabled).ToArray();
    }

    private static bool MatchesCountry(LiveTvChannelEntry entry, IReadOnlyCollection<string> countries)
    {
        if (countries.Count == 0 || countries.Any(c => c.Equals("ALL", StringComparison.OrdinalIgnoreCase) || c == "*"))
        {
            return true;
        }

        var haystack = $"{entry.Country} {entry.GroupTitle} {entry.TvgId}".ToLowerInvariant();
        foreach (var code in countries)
        {
            if (CountryAliases.TryGetValue(code.Trim(), out var aliases))
            {
                if (aliases.Any(a => haystack.Contains(a, StringComparison.OrdinalIgnoreCase))) return true;
            }
            else if (haystack.Contains(code.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return entry.SourceId is "iptv-org-de" or "iptv-org-deu" or "kodinerds";
    }

    private static string FormatM3u(IReadOnlyList<LiveTvChannelEntry> channels, IReadOnlyCollection<string> epgUrls)
    {
        var sb = new StringBuilder();
        sb.Append("#EXTM3U");
        if (epgUrls.Count > 0)
        {
            sb.Append(" x-tvg-url=\"").Append(string.Join(", ", epgUrls)).Append('"');
        }

        sb.AppendLine();
        foreach (var ch in channels)
        {
            sb.Append("#EXTINF:-1");
            if (!string.IsNullOrWhiteSpace(ch.TvgId)) sb.Append(" tvg-id=\"").Append(ch.TvgId.Replace("\"", "", StringComparison.Ordinal)).Append('"');
            if (!string.IsNullOrWhiteSpace(ch.TvgLogo)) sb.Append(" tvg-logo=\"").Append(ch.TvgLogo.Replace("\"", "", StringComparison.Ordinal)).Append('"');
            sb.Append(" group-title=\"").Append((ch.GroupTitle ?? "Live TV").Replace("\"", "", StringComparison.Ordinal)).Append("\",");
            sb.AppendLine(ch.Name);
            sb.AppendLine(ch.StreamUrl);
        }

        return sb.ToString();
    }

    private void TryWriteAtomicExport(string path, string content)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, content, Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to export Live TV playlist to {Path}", path);
        }
    }
}
