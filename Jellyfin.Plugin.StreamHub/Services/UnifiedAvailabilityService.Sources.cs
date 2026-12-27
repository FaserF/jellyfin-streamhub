using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamHub.Services;

public sealed partial class UnifiedAvailabilityService
{
    private Task CheckJellyfinLibrarySafeAsync(
        string query,
        string mediaType,
        string? tmdbId,
        string? tvdbId,
        string? imdbId,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings)
    {
        if (_libraryManager == null)
        {
            return Task.CompletedTask;
        }

        try
        {
            var kind = mediaType == "movie" ? BaseItemKind.Movie : BaseItemKind.Series;
            var items = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [kind],
                Recursive = true,
            });
            var normQ = ConsumetTitleResolver.NormalizeComparisonKey(query);
            foreach (var item in items)
            {
                var idMatch = (!string.IsNullOrWhiteSpace(tmdbId) && string.Equals(item.GetProviderId(MetadataProvider.Tmdb), tmdbId, StringComparison.OrdinalIgnoreCase)) ||
                              (!string.IsNullOrWhiteSpace(tvdbId) && string.Equals(item.GetProviderId(MetadataProvider.Tvdb), tvdbId, StringComparison.OrdinalIgnoreCase)) ||
                              (!string.IsNullOrWhiteSpace(imdbId) && string.Equals(item.GetProviderId(MetadataProvider.Imdb), imdbId, StringComparison.OrdinalIgnoreCase));
                var nameMatch = !string.IsNullOrEmpty(normQ) && ConsumetTitleResolver.NormalizeComparisonKey(item.Name).Contains(normQ, StringComparison.Ordinal);
                if (!idMatch && !nameMatch)
                {
                    continue;
                }

                var (qualities, audioLangs, subLangs, hasDub, hasSub) = UnifiedAvailabilityDirectAdapter.ExtractJellyfinLibraryStreams(item);
                matches.Add(new SourceAvailabilityMatch(
                    Source: "jellyfin",
                    Kind: "library",
                    Title: item.Name,
                    MatchedId: item.Id.ToString("N"),
                    MediaType: mediaType,
                    Available: true,
                    Qualities: qualities,
                    AudioLanguages: audioLangs,
                    SubtitleLanguages: subLangs,
                    HasDub: hasDub,
                    HasSub: hasSub,
                    EpisodeCount: null,
                    Score: idMatch ? 100 : 88));
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"jellyfin: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    private async Task CheckSeerrSafeAsync(
        string query,
        string mediaType,
        string? tmdbId,
        PluginConfiguration config,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings,
        CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var baseUrl = config.SeerrUrl.TrimEnd('/');
            var url = !string.IsNullOrWhiteSpace(tmdbId)
                ? $"{baseUrl}/api/v1/{mediaType}/{Uri.EscapeDataString(tmdbId)}"
                : $"{baseUrl}/api/v1/search?query={Uri.EscapeDataString(query)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-Api-Key", config.SeerrApiKey);
            using var resp = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                warnings.Add($"seerr: HTTP {(int)resp.StatusCode}");
                return;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (!string.IsNullOrWhiteSpace(tmdbId))
            {
                var status = doc.RootElement.TryGetProperty("mediaInfo", out var mi) && mi.TryGetProperty("status", out var st) && st.TryGetInt32(out var sv) ? sv : SeerrMediaStatus.Unknown;
                var title = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : (doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() : query);
                matches.Add(new SourceAvailabilityMatch(
                    Source: "seerr",
                    Kind: "seerr",
                    Title: title ?? query,
                    MatchedId: tmdbId,
                    MediaType: mediaType,
                    Available: status == SeerrMediaStatus.Available,
                    Qualities: Array.Empty<string>(),
                    AudioLanguages: Array.Empty<string>(),
                    SubtitleLanguages: Array.Empty<string>(),
                    HasDub: false,
                    HasSub: false,
                    EpisodeCount: null,
                    Score: status == SeerrMediaStatus.Available ? 95 : 70,
                    Notes: $"seerrStatus={SeerrMediaStatus.ToLabel(status)}"));
            }
            else if (doc.RootElement.TryGetProperty("results", out var res) && res.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in res.EnumerateArray().Take(5))
                {
                    var mt = item.TryGetProperty("mediaType", out var mte) ? mte.GetString() : mediaType;
                    if (!string.Equals(mt, mediaType, StringComparison.OrdinalIgnoreCase)) continue;
                    var id = item.TryGetProperty("id", out var ie) ? ie.ToString() : null;
                    var title = item.TryGetProperty("name", out var ne) ? ne.GetString() : (item.TryGetProperty("title", out var te) ? te.GetString() : null);
                    var status = item.TryGetProperty("mediaInfo", out var mi) && mi.TryGetProperty("status", out var st) && st.TryGetInt32(out var sv) ? sv : SeerrMediaStatus.Unknown;
                    matches.Add(new SourceAvailabilityMatch("seerr", "seerr", title ?? query, id, mediaType, status == SeerrMediaStatus.Available, [], [], [], false, false, null, status == SeerrMediaStatus.Available ? 90 : 65, Notes: $"seerrStatus={SeerrMediaStatus.ToLabel(status)}"));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            warnings.Add($"seerr: {ex.Message}");
        }
    }

    private async Task CheckConsumetSafeAsync(
        string query,
        string? altTitle,
        string mediaType,
        PluginConfiguration config,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings,
        CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            var baseUrl = config.ConsumetApiUrl.TrimEnd('/');
            var provider = !string.IsNullOrWhiteSpace(config.ConsumetProvider)
                ? config.ConsumetProvider.Trim().ToLowerInvariant()
                : "hianime";
            var queries = new[] { query, altTitle }
                .Where(q => !string.IsNullOrWhiteSpace(q))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var proxyKey = !string.IsNullOrWhiteSpace(config.ConsumetProxyApiKey)
                ? config.ConsumetProxyApiKey.Trim()
                : Environment.GetEnvironmentVariable("CONSUMET_PROXY_API_KEY")?.Trim();

            (string? Id, string? Title) top = default;
            foreach (var q in queries)
            {
                using var req = CreateConsumetRequest($"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/search/{Uri.EscapeDataString(q!)}", proxyKey);
                using var resp = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    warnings.Add($"consumet({provider}): HTTP {(int)resp.StatusCode}");
                    continue;
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var normQ = ConsumetTitleResolver.NormalizeComparisonKey(q!);
                top = arr.EnumerateArray()
                    .Select(el => (Id: el.TryGetProperty("id", out var ie) ? ie.GetString() : null, Title: el.TryGetProperty("title", out var te) ? te.GetString() : null))
                    .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.Title) && ConsumetTitleResolver.NormalizeComparisonKey(x.Title).Contains(normQ, StringComparison.Ordinal));
                if (!string.IsNullOrWhiteSpace(top.Id))
                {
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(top.Id))
            {
                return;
            }

            int? epCount = null;
            bool hasDistinctDub = false;
            var qualities = new List<string>();
            using var infoReq = CreateConsumetRequest($"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/info/{Uri.EscapeDataString(top.Id)}", proxyKey);
            using var infoResp = await _httpClient.SendAsync(infoReq, cts.Token).ConfigureAwait(false);
            if (infoResp.IsSuccessStatusCode)
            {
                using var infoDoc = JsonDocument.Parse(await infoResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (infoDoc.RootElement.TryGetProperty("episodes", out var eps) && eps.ValueKind == JsonValueKind.Array)
                {
                    epCount = eps.GetArrayLength();
                    var firstId = epCount > 0 && eps[0].TryGetProperty("id", out var eid) ? eid.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(firstId))
                    {
                        var subTask = FetchConsumetTextAsync($"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/stream/{Uri.EscapeDataString(firstId)}/master.m3u8?category=sub", proxyKey, cts.Token);
                        var dubTask = FetchConsumetTextAsync($"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/stream/{Uri.EscapeDataString(firstId)}/master.m3u8?category=dub", proxyKey, cts.Token);
                        await Task.WhenAll(subTask, dubTask).ConfigureAwait(false);
                        var subM3u8 = await subTask.ConfigureAwait(false);
                        var dubM3u8 = await dubTask.ConfigureAwait(false);
                        var subUrls = ExtractVariantUrls(subM3u8);
                        var dubUrls = ExtractVariantUrls(dubM3u8);
                        hasDistinctDub = dubUrls.Count > 0 && !subUrls.SequenceEqual(dubUrls, StringComparer.Ordinal);
                        qualities = ExtractResolutions(subM3u8);
                    }
                }
            }

            var audio = hasDistinctDub ? new[] { "jpn", "eng" } : new[] { "jpn" };
            matches.Add(new SourceAvailabilityMatch(
                Source: $"consumet:{provider}",
                Kind: "streaming",
                Title: System.Net.WebUtility.HtmlDecode(top.Title ?? query),
                MatchedId: top.Id,
                MediaType: mediaType,
                Available: epCount is > 0,
                Qualities: qualities,
                AudioLanguages: audio,
                SubtitleLanguages: ["eng"],
                HasDub: hasDistinctDub,
                HasSub: true,
                EpisodeCount: epCount,
                Score: hasDistinctDub ? 85 : 80,
                Notes: hasDistinctDub ? $"Distinct dub & sub streams verified ({provider})" : $"Sub/JP stream only ({provider})"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            warnings.Add($"consumet: {ex.Message}");
        }
    }

    private async Task CheckProwlarrSafeAsync(
        string query,
        string? altTitle,
        int? season,
        string mediaType,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings,
        CancellationToken ct)
    {
        var baseUrl = ResolveProwlarrBaseUrl();
        var apiKey = Environment.GetEnvironmentVariable("PROWLARR_API_KEY")?.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        // Build budgeted, scoped queries to avoid Prowlarr ~363-result truncation and find DE/Romaji dub packs without spamming.
        var scopedQueries = BuildProwlarrQueries(query, altTitle, season, mediaType);
        var seenReleases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byIndexer = new Dictionary<string, List<(string Title, string? Guid)>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(25));

            foreach (var sq in scopedQueries)
            {
                if (cts.IsCancellationRequested)
                {
                    break;
                }

                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/search?query={Uri.EscapeDataString(sq)}&type=search");
                req.Headers.Add("X-Api-Key", apiKey);
                using var resp = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    warnings.Add($"prowlarr({sq}): HTTP {(int)resp.StatusCode}");
                    continue;
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var indexer = el.TryGetProperty("indexer", out var ix) ? (ix.GetString() ?? "prowlarr") : "prowlarr";
                    if (string.Equals(indexer, "AnimeKai", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var title = el.TryGetProperty("title", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                    if (string.IsNullOrWhiteSpace(title) || BlockedReleaseRegex.IsMatch(title))
                    {
                        continue;
                    }

                    if (!MatchesRequestedTitle(title, query, altTitle))
                    {
                        continue;
                    }

                    var guid = el.TryGetProperty("guid", out var ge) ? ge.GetString() : null;
                    var dedupKey = !string.IsNullOrWhiteSpace(guid) ? guid! : $"{indexer}|{title}";
                    if (!seenReleases.Add(dedupKey))
                    {
                        continue;
                    }

                    if (!byIndexer.TryGetValue(indexer, out var list))
                    {
                        list = [];
                        byIndexer[indexer] = list;
                    }

                    list.Add((title, guid));
                }
            }

            foreach (var (indexer, releases) in byIndexer)
            {
                var qSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var aSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var deEps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var enDubFound = false;
                var hasDub = false;
                var hasSub = false;
                var sampleTitle = releases[0].Title;
                foreach (var (t, _) in releases)
                {
                    var (qs, aus, dub, sub) = ParseReleaseSignals(t);
                    foreach (var q in qs) qSet.Add(q);
                    foreach (var a in aus) aSet.Add(a);
                    hasDub |= dub;
                    hasSub |= sub;
                    if (dub && aus.Any(a => a.Equals("deu", StringComparison.OrdinalIgnoreCase)))
                    {
                        var epMatch = Regex.Match(t, @"S\d{2}E\d{2}", RegexOptions.IgnoreCase);
                        if (epMatch.Success)
                        {
                            deEps.Add(epMatch.Value.ToUpperInvariant());
                        }
                        sampleTitle = t;
                    }
                    else if (dub && aus.Any(a => a.Equals("eng", StringComparison.OrdinalIgnoreCase)) && !enDubFound)
                    {
                        enDubFound = true;
                        if (deEps.Count == 0)
                        {
                            sampleTitle = t;
                        }
                    }
                }

                var noteParts = new List<string> { $"{releases.Count} release(s) on {indexer}" };
                if (deEps.Count > 0)
                {
                    noteParts.Add($"DE dual: {deEps.Count} ep(s)");
                }
                if (enDubFound)
                {
                    noteParts.Add("EN dual detected");
                }

                matches.Add(new SourceAvailabilityMatch(
                    Source: indexer,
                    Kind: "indexer",
                    Title: sampleTitle,
                    MatchedId: null,
                    MediaType: mediaType,
                    Available: true,
                    Qualities: qSet.OrderByDescending(RankQuality).ToList(),
                    AudioLanguages: aSet.ToList(),
                    SubtitleLanguages: hasSub ? ["eng"] : [],
                    HasDub: hasDub,
                    HasSub: hasSub,
                    EpisodeCount: deEps.Count > 0 ? deEps.Count : releases.Count,
                    Score: deEps.Count > 0 ? 84 : (hasDub ? 78 : 60),
                    Notes: string.Join(" | ", noteParts)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            warnings.Add($"prowlarr: {ex.Message}");
        }
    }

    internal static bool MatchesRequestedTitle(string releaseTitle, string query, string? altTitle)
    {
        var normRelease = ConsumetTitleResolver.NormalizeComparisonKey(releaseTitle);
        if (string.IsNullOrEmpty(normRelease)) return false;
        foreach (var candidate in new[] { query, altTitle })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var normCand = ConsumetTitleResolver.NormalizeComparisonKey(candidate);
            if (normCand.Length >= 4 && normRelease.Contains(normCand, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    internal static IReadOnlyList<string> BuildProwlarrQueries(string query, string? altTitle, int? season, string mediaType)
    {
        var list = new List<string>(4);
        var cleanPrimary = query.Trim();
        var sTag = !string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) && season is > 0
            ? $" S{season.Value:00}"
            : string.Empty;
        list.Add($"{cleanPrimary}{sTag}");
        if (!string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
        {
            list.Add($"{cleanPrimary}{sTag} german");
        }
        else
        {
            list.Add($"{cleanPrimary} german");
        }

        if (!string.IsNullOrWhiteSpace(altTitle) &&
            !string.Equals(altTitle.Trim(), cleanPrimary, StringComparison.OrdinalIgnoreCase))
        {
            list.Add($"{altTitle.Trim()} dual");
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
    }

    private static HttpRequestMessage CreateConsumetRequest(string url, string? proxyKey)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(proxyKey)) req.Headers.TryAddWithoutValidation("x-proxy-api-key", proxyKey);
        return req;
    }

    private async Task<string> FetchConsumetTextAsync(string url, string? proxyKey, CancellationToken ct)
    {
        using var req = CreateConsumetRequest(url, proxyKey);
        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode ? await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : string.Empty;
    }

    private static List<string> ExtractVariantUrls(string m3u8) =>
        Regex.Matches(m3u8, @"u=([^&\s]+)")
            .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static List<string> ExtractResolutions(string m3u8) =>
        Regex.Matches(m3u8, @"RESOLUTION=\d+x(\d+)")
            .Select(m => $"{m.Groups[1].Value}p")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(RankQuality)
            .ToList();

    private static string NormalizeQuality(string raw) => raw.ToLowerInvariant() switch
    {
        "4k" => "2160p",
        "webdl" => "WEB-DL",
        _ => raw.Contains("p", StringComparison.OrdinalIgnoreCase) ? raw.ToLowerInvariant() : raw.ToUpperInvariant(),
    };

    private static int RankQuality(string q) => q.ToLowerInvariant() switch
    {
        "2160p" => 50,
        "1080p" => 40,
        "720p" => 30,
        "480p" => 20,
        "360p" => 10,
        "remux" => 45,
        "bluray" => 35,
        _ => 1,
    };
}
