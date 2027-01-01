using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Providers.Movies;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public partial class NewznabIndexerService
{
    /// <summary>
    /// Generates a synthetic XML NZB file embedding the release token for AnimeDownloadEmulationService.
    /// </summary>
    public string BuildSyntheticNzb(string encodedToken)
    {
        var token = DecodeToken(encodedToken);
        var title = token?.ShowTitle ?? "AnimeKai Release";
        XNamespace nzbNs = "http://www.newzbin.com/DTD/2003/nzb";
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(nzbNs + "nzb",
                new XElement(nzbNs + "head",
                    new XElement(nzbNs + "meta", new XAttribute("type", "title"), title),
                    new XElement(nzbNs + "meta", new XAttribute("type", "animekai-token"), encodedToken)),
                new XElement(nzbNs + "file",
                    new XAttribute("poster", "AnimeKai"),
                    new XAttribute("date", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("subject", $"{title}.mkv"),
                    new XElement(nzbNs + "groups", new XElement(nzbNs + "group", "alt.binaries.animekai")),
                    new XElement(nzbNs + "segments",
                        new XElement(nzbNs + "segment", new XAttribute("bytes", "350000000"), new XAttribute("number", "1"), $"animekai-{Guid.NewGuid():N}@animekai.local")))));

        return doc.Declaration + Environment.NewLine + doc;
    }

    internal static string EncodeToken(NzbPayloadToken payload) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static NzbPayloadToken? DecodeToken(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return null;
        }

        try
        {
            var b64 = encoded.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }

            var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            return JsonSerializer.Deserialize<NzbPayloadToken>(json);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    private async Task<string?> ResolveTitleFromExternalIdAsync(string? tvdbId, string? imdbId, string? tmdbId, string mode, PluginConfiguration config, CancellationToken cancellationToken)
    {
        var (source, id) = !string.IsNullOrWhiteSpace(tvdbId) ? ("thetvdb", tvdbId)
            : !string.IsNullOrWhiteSpace(tmdbId) ? ("themoviedb", tmdbId)
            : !string.IsNullOrWhiteSpace(imdbId) ? ("imdb", imdbId)
            : (null, null);

        if (source == null || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var cacheKey = $"{source}:{id}";
        if (ExternalTitleCache.TryGetValue(cacheKey, out var cachedTitle))
        {
            return cachedTitle;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            var url = $"https://api.ani.zip/mappings?{source}_id={Uri.EscapeDataString(id)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Jellyfin-StreamHub/1.5");
            using var resp = await _httpClient.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("episodes", out var epsEl) && epsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var epProp in epsEl.EnumerateObject())
                    {
                        if (epProp.Value.TryGetProperty("airdate", out var airEl) && airEl.ValueKind == JsonValueKind.String)
                        {
                            var yr = ExtractYear(airEl.GetString());
                            if (!string.IsNullOrEmpty(yr))
                            {
                                ExternalYearCache[cacheKey] = yr;
                                break;
                            }
                        }
                    }
                }
                if (doc.RootElement.TryGetProperty("titles", out var titles))
                {
                    foreach (var key in new[] { "en", "x-jat", "ja" })
                    {
                        if (titles.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(val.GetString()))
                        {
                            var cleaned = CleanExternalTitle(val.GetString()!);
                            if (!string.IsNullOrWhiteSpace(cleaned))
                            {
                                ExternalTitleCache[cacheKey] = cleaned;
                                return cleaned;
                            }
                        }
                    }
                }
            }
            else
            {
                _logger.LogDebug("ani.zip title resolution returned HTTP {Status} for {Source}={Id}", (int)resp.StatusCode, source, id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ani.zip title resolution failed for {Source}={Id}", LogSanitizer.Sanitize(source), LogSanitizer.Sanitize(id));
        }

        if (int.TryParse(tmdbId, out var numericTmdbId) && numericTmdbId > 0 &&
            !string.IsNullOrWhiteSpace(config.SeerrUrl) && !string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            try
            {
                using var seerrCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                seerrCts.CancelAfter(TimeSpan.FromSeconds(5));
                var bridge = new SeerrBridgeService(_httpClient, Microsoft.Extensions.Logging.Abstractions.NullLogger<SeerrBridgeService>.Instance);
                var mediaType = string.Equals(mode, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
                var seerrMeta = await bridge.ResolveMediaTitleAsync(numericTmdbId, mediaType, config, seerrCts.Token).ConfigureAwait(false);
                if (seerrMeta is { } meta)
                {
                    var cleaned = CleanExternalTitle(meta.Title);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        ExternalTitleCache[cacheKey] = cleaned;
                        if (!string.IsNullOrWhiteSpace(meta.Year))
                        {
                            ExternalYearCache[cacheKey] = meta.Year;
                        }

                        return cleaned;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Seerr title resolution failed for TMDB={Id}", numericTmdbId);
            }
        }

        return null;
    }

    private static string CleanExternalTitle(string raw)
    {
        var s = raw.Replace('`', '\'').Replace("//", " ", StringComparison.Ordinal).Replace('/', ' ').Trim();
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ");
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s*\(\d{4}\)\s*$", string.Empty).Trim();
    }

    private static string? GetCachedExternalYear(string? tvdbId, string? imdbId, string? tmdbId)
    {
        var (source, id) = !string.IsNullOrWhiteSpace(tvdbId) ? ("thetvdb", tvdbId)
            : !string.IsNullOrWhiteSpace(tmdbId) ? ("themoviedb", tmdbId)
            : !string.IsNullOrWhiteSpace(imdbId) ? ("imdb", imdbId)
            : (null, null);
        return source != null && !string.IsNullOrWhiteSpace(id) && ExternalYearCache.TryGetValue($"{source}:{id}", out var yr) ? yr : null;
    }

    private static string? ExtractYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(raw, @"\b(19|20)\d{2}\b");
        return m.Success ? m.Value : null;
    }

    private static string FormatMovieTitleWithYear(string title, string? year)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(title, @"\b(19|20)\d{2}\b") || string.IsNullOrWhiteSpace(year))
        {
            return title;
        }
        return $"{title} ({year})";
    }

    private async Task<List<ConsumetSearchItem>> SearchConsumetAsync(string query, PluginConfiguration config, CancellationToken cancellationToken)
    {
        var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant();
        var cacheKey = $"{provider}:{query}";
        if (SearchCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return cached.Items;
        }

        var list = new List<ConsumetSearchItem>();
        try
        {
            var baseUrl = config.ConsumetApiUrl.TrimEnd('/');
            var url = $"{baseUrl}/anime/{provider}/search/{Uri.EscapeDataString(query)}";
            using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                _httpClient,
                url,
                cancellationToken: cancellationToken,
                apiKey: config.ConsumetProxyApiKey).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("results", out var resEl) && resEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in resEl.EnumerateArray())
                {
                    var id = r.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    var title = r.TryGetProperty("title", out var tEl) ? HttpUtility.HtmlDecode(tEl.GetString()) : null;
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(title))
                    {
                        list.Add(new ConsumetSearchItem(id, title));
                    }
                }
            }
            if (list.Count > 0)
            {
                var now = DateTime.UtcNow;
                SearchCache[cacheKey] = (now.AddMinutes(5), list);
                if (SearchCache.Count > 256)
                {
                    foreach (var kv in SearchCache) if (kv.Value.ExpiresUtc <= now) SearchCache.TryRemove(kv.Key, out _);
                    if (SearchCache.Count > 256) foreach (var kv in SearchCache.OrderBy(x => x.Value.ExpiresUtc).Take(SearchCache.Count - 256)) SearchCache.TryRemove(kv.Key, out _);
                }

                if (ExternalTitleCache.Count > 512)
                {
                    foreach (var k in ExternalTitleCache.Keys.Take(ExternalTitleCache.Count - 256)) ExternalTitleCache.TryRemove(k, out _);
                }

                if (ExternalYearCache.Count > 512)
                {
                    foreach (var k in ExternalYearCache.Keys.Take(ExternalYearCache.Count - 256)) ExternalYearCache.TryRemove(k, out _);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Consumet Newznab search failed for {Query}", LogSanitizer.Sanitize(query));
        }

        return list;
    }

    private static readonly HashSet<string> TitleStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "into", "about", "that", "this", "what", "whats", "getting",
        "your", "you", "are", "was", "were", "has", "have", "had", "not", "but", "all", "can", "out", "off"
    };

    internal static bool HasVerifiedDub(ConsumetAnimeInfo? info)
    {
        if (info is null)
        {
            return false;
        }

        if (info.HasDub.HasValue)
        {
            return info.HasDub.Value;
        }

        if (!string.IsNullOrWhiteSpace(info.SubOrDub))
        {
            return info.SubOrDub.Equals("both", StringComparison.OrdinalIgnoreCase)
                || info.SubOrDub.Equals("dub", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    internal static string BuildConsumetReleaseTitle(
        string showTitle,
        int season,
        int episode,
        bool isMovie,
        string? year,
        bool hasDub,
        bool isPack = false)
    {
        var safeTitle = SanitizeTitle(showTitle);
        var langTags = hasDub
            ? "[English][Dual-Audio][Multi-Sub]"
            : "[Japanese][Multi-Sub]";

        if (isPack)
        {
            return $"[AnimeKai] {safeTitle} - S{season:D2} [1080p][WEB-DL][STRM]{langTags}";
        }

        return isMovie
            ? $"[AnimeKai] {FormatMovieTitleWithYear(safeTitle, year)} [1080p][WEB-DL][STRM]{langTags}"
            : $"[AnimeKai] {safeTitle} - S{season:D2}E{episode:D2} [1080p][WEB-DL][STRM]{langTags}";
    }

    internal static List<ConsumetSearchItem> RankAndFilterConsumetResults(List<ConsumetSearchItem> items, string query, int? season)
    {
        var rawTokens = query.ToLowerInvariant()
            .Split(new[] { ' ', ':', '-', '_', '!', '?', '\'', '’', '(', ')', '[', ']', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length > 1)
            .ToList();
        var significantTokens = rawTokens.Where(t => !TitleStopWords.Contains(t)).ToHashSet(StringComparer.Ordinal);
        var qTokens = significantTokens.Count > 0 ? significantTokens : rawTokens.ToHashSet(StringComparer.Ordinal);
        if (qTokens.Count == 0)
        {
            return new List<ConsumetSearchItem>();
        }

        var normalizedQuery = string.Join(' ', rawTokens);
        var minOverlap = qTokens.Count <= 2 ? qTokens.Count : Math.Max(2, (int)Math.Ceiling(qTokens.Count * 0.5));

        var scored = items.Select(item =>
        {
            var tLower = item.Title.ToLowerInvariant();
            var tTokensList = tLower
                .Split(new[] { ' ', ':', '-', '_', '!', '?', '\'', '’', '(', ')', '[', ']', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length > 1)
                .ToList();
            var tTokens = tTokensList.ToHashSet(StringComparer.Ordinal);
            var normalizedTitle = string.Join(' ', tTokensList);
            var overlap = qTokens.Count(t => tTokens.Contains(t));
            var exactContains = normalizedTitle.Contains(normalizedQuery, StringComparison.Ordinal)
                || normalizedQuery.Contains(normalizedTitle, StringComparison.Ordinal);
            var bonus = (season is >= 2 && (tLower.Contains($"season {season}") || tLower.Contains($" {season}"))) ? 2 : 0;
            var exactBonus = exactContains ? 20 : 0;
            var penalty = (tLower.Contains("special") || tLower.Contains("recap")) ? 2 : 0;
            return (item, overlap, exactContains, score: overlap * 10 + exactBonus + bonus - penalty);
        })
        .Where(x => x.exactContains || x.overlap >= minOverlap)
        .OrderByDescending(x => x.score)
        .Select(x => x.item)
        .ToList();

        return scored;
    }

    private async Task<ConsumetAnimeInfo?> FetchConsumetInfoAsync(string slug, PluginConfiguration config, CancellationToken cancellationToken)
    {
        try
        {
            var baseUrl = config.ConsumetApiUrl.TrimEnd('/');
            var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant();
            var url = $"{baseUrl}/anime/{provider}/info/{Uri.EscapeDataString(slug)}";
            using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                _httpClient,
                url,
                cancellationToken: cancellationToken,
                apiKey: config.ConsumetProxyApiKey).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ConsumetAnimeInfo>(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Consumet Newznab info failed for {Slug}", slug);
            return null;
        }
    }

    private static string DetectMediathekLanguageTag(string? title, string? description, string? channel)
    {
        var combined = $"{title} {description} {channel}";
        if (combined.Contains("OmU", StringComparison.OrdinalIgnoreCase) || combined.Contains("OV", StringComparison.OrdinalIgnoreCase))
        {
            return "English.GermanSub";
        }

        if (combined.Contains("französisch", StringComparison.OrdinalIgnoreCase) || combined.Contains("ARTE.FR", StringComparison.OrdinalIgnoreCase))
        {
            return "French";
        }

        if (combined.Contains("englisch", StringComparison.OrdinalIgnoreCase))
        {
            return "English";
        }

        return "German";
    }

    private static XElement BuildRssItem(
        string title,
        string downloadUrl,
        string guid,
        string category,
        int season,
        int episode,
        string? tvdbId,
        string? imdbId,
        string? tmdbId)
    {
        XNamespace newznab = "http://www.newznab.com/DTD/2010/feeds/attributes/";
        var pubDate = DateTimeOffset.UtcNow.ToString("r", CultureInfo.InvariantCulture);
        var item = new XElement("item",
            new XElement("title", title),
            new XElement("guid", new XAttribute("isPermaLink", "false"), guid),
            new XElement("link", downloadUrl),
            new XElement("pubDate", pubDate),
            new XElement("category", category),
            new XElement("enclosure",
                new XAttribute("url", downloadUrl),
                new XAttribute("length", "350000000"),
                new XAttribute("type", "application/x-nzb")),
            new XElement(newznab + "attr", new XAttribute("name", "category"), new XAttribute("value", category)),
            new XElement(newznab + "attr", new XAttribute("name", "size"), new XAttribute("value", "350000000")),
            new XElement(newznab + "attr", new XAttribute("name", "season"), new XAttribute("value", season.ToString(CultureInfo.InvariantCulture))),
            new XElement(newznab + "attr", new XAttribute("name", "episode"), new XAttribute("value", episode.ToString(CultureInfo.InvariantCulture))));

        if (!string.IsNullOrWhiteSpace(tvdbId))
        {
            item.Add(new XElement(newznab + "attr", new XAttribute("name", "tvdbid"), new XAttribute("value", tvdbId)));
        }

        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            item.Add(new XElement(newznab + "attr", new XAttribute("name", "imdb"), new XAttribute("value", imdbId.TrimStart('t'))));
        }

        if (!string.IsNullOrWhiteSpace(tmdbId))
        {
            item.Add(new XElement(newznab + "attr", new XAttribute("name", "tmdbid"), new XAttribute("value", tmdbId)));
        }

        return item;
    }

    private static string SanitizeTitle(string title) =>
        title.Replace('/', ' ').Replace('\\', ' ').Trim();

    internal sealed record ConsumetSearchItem(string Id, string Title);
}
