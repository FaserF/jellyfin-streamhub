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
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Checks title availability, qualities, and real audio languages across ALL configured sources
/// (Jellyfin library, Seerr/Jellyseerr, Consumet proxy, and optional Prowlarr/streaming sources),
/// returning a uniform Seerr-style report and syncing status back to Seerr.
/// </summary>
public sealed class UnifiedAvailabilityService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, (DateTime At, UnifiedAvailabilityReport Report)> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex QualityRegex = new(@"\b(2160p|4k|1080p|720p|480p|360p|remux|bluray|web-?dl|webrip)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DualAudioRegex = new(@"\b(dual[- ]?audio|multi[- ]?audio|dubbed|eng(lish)?[.\s-]*dub|ger(man)?[.\s-]*dub)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SubtitleOnlyBlockRegex = new(@"\[\s*multiple\s+subtitle\s*\]|\bmulti[- ]?sub(s|title|titles)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GermanAudioRegex = new(@"\b(german|deutsch|ger\.?dub|dl\.?ger|german\.dl)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EnglishAudioRegex = new(@"\b(english|eng\.?dub|dual[- ]?audio)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ILibraryManager? _libraryManager;
    private readonly HttpClient _httpClient;
    private readonly SeerrBridgeService? _seerrBridge;
    private readonly ILogger<UnifiedAvailabilityService> _logger;

    public UnifiedAvailabilityService(
        IHttpClientFactory httpClientFactory,
        ILogger<UnifiedAvailabilityService> logger,
        ILibraryManager? libraryManager = null,
        SeerrBridgeService? seerrBridge = null)
    {
        _httpClient = httpClientFactory.CreateClient();
        _logger = logger;
        _libraryManager = libraryManager;
        _seerrBridge = seerrBridge;
    }

    public static IReadOnlyList<string> ListConfiguredSources(PluginConfiguration config)
    {
        var list = new List<string> { "jellyfin", "emby" };
        if (!string.IsNullOrWhiteSpace(config.SeerrUrl) && !string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            list.Add("seerr");
        }

        if (!string.IsNullOrWhiteSpace(config.ConsumetApiUrl))
        {
            list.Add("consumet");
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PROWLARR_URL")) &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PROWLARR_API_KEY")))
        {
            list.Add("prowlarr");
        }

        return list;
    }

    public async Task<UnifiedAvailabilityReport> CheckAllSourcesAsync(
        string query,
        string? mediaType = null,
        string? tmdbId = null,
        string? tvdbId = null,
        string? imdbId = null,
        bool reportToSeerr = false,
        PluginConfiguration? configOverride = null,
        CancellationToken cancellationToken = default)
    {
        var config = configOverride ?? Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var normType = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
        var cacheKey = $"{normType}|{query.Trim().ToLowerInvariant()}|{tmdbId}|{tvdbId}|{imdbId}";
        if (!reportToSeerr && Cache.TryGetValue(cacheKey, out var cached) && (DateTime.UtcNow - cached.At) < CacheTtl)
        {
            return cached.Report;
        }

        var sourcesChecked = ListConfiguredSources(config);
        var warnings = new List<string>();
        var matches = new ConcurrentBag<SourceAvailabilityMatch>();

        var tasks = new List<Task>
        {
            CheckJellyfinLibrarySafeAsync(query, normType, tmdbId, tvdbId, imdbId, matches, warnings),
            Task.Run(() => UnifiedAvailabilityProviders.CheckEmbyProfiles(query, normType, matches, warnings), cancellationToken),
        };

        if (sourcesChecked.Contains("seerr", StringComparer.OrdinalIgnoreCase))
        {
            tasks.Add(CheckSeerrSafeAsync(query, normType, tmdbId, config, matches, warnings, cancellationToken));
        }

        if (sourcesChecked.Contains("consumet", StringComparer.OrdinalIgnoreCase))
        {
            tasks.Add(CheckConsumetSafeAsync(query, normType, config, matches, warnings, cancellationToken));
        }

        if (sourcesChecked.Contains("prowlarr", StringComparer.OrdinalIgnoreCase))
        {
            tasks.Add(CheckProwlarrSafeAsync(query, normType, matches, warnings, cancellationToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (StreamHubPolicyGate.IsExcluded(config, query, tmdbId, tvdbId, imdbId))
        {
            warnings.Add("blocked: matched ConsumetExcludedShows");
        }

        var ordered = matches
            .Where(m => !StreamHubPolicyGate.IsExcluded(config, m.Title, m.MatchedId))
            .OrderByDescending(m => UnifiedAvailabilityProviders.ComputeUpgradeRank(m.Qualities, m.HasDub, m.HasSub))
            .ThenByDescending(m => m.Score)
            .ThenByDescending(m => m.Available)
            .ToList();
        var allQualities = ordered.SelectMany(m => m.Qualities).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(RankQuality).ToList();
        var allAudio = ordered.SelectMany(m => m.AudioLanguages).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var hasEnDub = ordered.Any(m => m.HasDub && m.AudioLanguages.Any(l => l.Equals("eng", StringComparison.OrdinalIgnoreCase)));
        var hasDeDub = ordered.Any(m => m.HasDub && m.AudioLanguages.Any(l => l.Equals("deu", StringComparison.OrdinalIgnoreCase)));
        var hasSub = ordered.Any(m => m.HasSub);
        var mediaStatus = ComputeAggregateSeerrStatus(ordered);

        var seerrSynced = false;
        if (reportToSeerr && _seerrBridge != null && mediaStatus == SeerrMediaStatus.Available &&
            !string.IsNullOrWhiteSpace(config.SeerrUrl) && !string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            try
            {
                await _seerrBridge.TriggerLibrarySyncAsync(config, includeFullAndAvailability: true, cancellationToken).ConfigureAwait(false);
                seerrSynced = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"seerr-sync: {ex.Message}");
                _logger.LogDebug(ex, "Seerr availability callback failed for {Query}", query);
            }
        }

        var report = new UnifiedAvailabilityReport(
            Query: query.Trim(),
            MediaType: normType,
            TmdbId: tmdbId,
            TvdbId: tvdbId,
            ImdbId: imdbId,
            MediaStatus: mediaStatus,
            MediaStatusLabel: SeerrMediaStatus.ToLabel(mediaStatus),
            SeerrSynced: seerrSynced,
            BestQuality: allQualities.FirstOrDefault(),
            HasEnglishDub: hasEnDub,
            HasGermanDub: hasDeDub,
            HasSub: hasSub,
            AvailableQualities: allQualities,
            AvailableAudioLanguages: allAudio,
            SourcesChecked: sourcesChecked,
            Sources: ordered,
            Warnings: warnings,
            CheckedAtUtc: DateTime.UtcNow);

        Cache[cacheKey] = (DateTime.UtcNow, report);
        return report;
    }

    internal static int ComputeAggregateSeerrStatus(IReadOnlyCollection<SourceAvailabilityMatch> matches)
    {
        if (matches.Any(m => m.Kind == "library" && m.Available))
        {
            return SeerrMediaStatus.Available;
        }

        if (matches.Any(m => m.Kind == "seerr" && m.Available))
        {
            return SeerrMediaStatus.Available;
        }

        if (matches.Any(m => m.Kind == "streaming" && m.Available))
        {
            return SeerrMediaStatus.Available;
        }

        if (matches.Any(m => m.Kind == "indexer" && m.Available))
        {
            return SeerrMediaStatus.Processing;
        }

        return matches.Count > 0 ? SeerrMediaStatus.Pending : SeerrMediaStatus.Unknown;
    }

    internal static (IReadOnlyList<string> Qualities, IReadOnlyList<string> AudioLanguages, bool HasDub, bool HasSub) ParseReleaseSignals(string title)
    {
        var qualities = QualityRegex.Matches(title)
            .Select(m => NormalizeQuality(m.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var hasSubBlock = SubtitleOnlyBlockRegex.IsMatch(title);
        var hasRealDualOrDub = DualAudioRegex.IsMatch(title);
        var hasSub = hasSubBlock || title.Contains("sub", StringComparison.OrdinalIgnoreCase);

        var audio = new List<string>();
        if (hasRealDualOrDub)
        {
            audio.Add("jpn");
            if (EnglishAudioRegex.IsMatch(title) || !GermanAudioRegex.IsMatch(title))
            {
                audio.Add("eng");
            }

            if (GermanAudioRegex.IsMatch(title))
            {
                audio.Add("deu");
            }
        }
        else if (!hasSubBlock && GermanAudioRegex.IsMatch(title) && !title.Contains("[GER]", StringComparison.OrdinalIgnoreCase))
        {
            audio.Add("deu");
        }
        else
        {
            audio.Add("jpn");
        }

        return (qualities, audio.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), hasRealDualOrDub, hasSub);
    }

    private Task CheckJellyfinLibrarySafeAsync(
        string query,
        string mediaType,
        string? tmdbId,
        string? tvdbId,
        string? imdbId,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        List<string> warnings)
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

                matches.Add(new SourceAvailabilityMatch(
                    Source: "jellyfin",
                    Kind: "library",
                    Title: item.Name,
                    MatchedId: item.Id.ToString("N"),
                    MediaType: mediaType,
                    Available: true,
                    Qualities: Array.Empty<string>(),
                    AudioLanguages: Array.Empty<string>(),
                    SubtitleLanguages: Array.Empty<string>(),
                    HasDub: false,
                    HasSub: true,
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
        List<string> warnings,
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"seerr: {ex.Message}");
        }
    }

    private async Task CheckConsumetSafeAsync(
        string query,
        string mediaType,
        PluginConfiguration config,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            var baseUrl = config.ConsumetApiUrl.TrimEnd('/');
            var searchUrl = $"{baseUrl}/anime/hianime/search/{Uri.EscapeDataString(query)}";
            using var resp = await _httpClient.GetAsync(searchUrl, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                warnings.Add($"consumet: HTTP {(int)resp.StatusCode}");
                return;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var normQ = ConsumetTitleResolver.NormalizeComparisonKey(query);
            var top = arr.EnumerateArray()
                .Select(el => (Id: el.TryGetProperty("id", out var ie) ? ie.GetString() : null, Title: el.TryGetProperty("title", out var te) ? te.GetString() : null))
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.Title) && ConsumetTitleResolver.NormalizeComparisonKey(x.Title).Contains(normQ, StringComparison.Ordinal));
            if (string.IsNullOrWhiteSpace(top.Id))
            {
                return;
            }

            int? epCount = null;
            bool hasDistinctDub = false;
            var qualities = new List<string>();
            using var infoResp = await _httpClient.GetAsync($"{baseUrl}/anime/hianime/info/{Uri.EscapeDataString(top.Id)}", cts.Token).ConfigureAwait(false);
            if (infoResp.IsSuccessStatusCode)
            {
                using var infoDoc = JsonDocument.Parse(await infoResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (infoDoc.RootElement.TryGetProperty("episodes", out var eps) && eps.ValueKind == JsonValueKind.Array)
                {
                    epCount = eps.GetArrayLength();
                    var firstId = epCount > 0 && eps[0].TryGetProperty("id", out var eid) ? eid.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(firstId))
                    {
                        var subTask = _httpClient.GetStringAsync($"{baseUrl}/anime/hianime/stream/{Uri.EscapeDataString(firstId)}/master.m3u8?category=sub", cts.Token);
                        var dubTask = _httpClient.GetStringAsync($"{baseUrl}/anime/hianime/stream/{Uri.EscapeDataString(firstId)}/master.m3u8?category=dub", cts.Token);
                        await Task.WhenAll(subTask, dubTask).ConfigureAwait(false);
                        var subUrls = ExtractVariantUrls(subTask.Result);
                        var dubUrls = ExtractVariantUrls(dubTask.Result);
                        hasDistinctDub = dubUrls.Count > 0 && !subUrls.SequenceEqual(dubUrls, StringComparer.Ordinal);
                        qualities = ExtractResolutions(subTask.Result);
                    }
                }
            }

            var audio = hasDistinctDub ? new[] { "jpn", "eng" } : new[] { "jpn" };
            matches.Add(new SourceAvailabilityMatch(
                Source: "consumet",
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
                Notes: hasDistinctDub ? "Distinct dub & sub streams verified" : "Sub/JP stream only (dub matches sub URL)"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"consumet: {ex.Message}");
        }
    }

    private async Task CheckProwlarrSafeAsync(
        string query,
        string mediaType,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        List<string> warnings,
        CancellationToken ct)
    {
        var baseUrl = Environment.GetEnvironmentVariable("PROWLARR_URL")?.TrimEnd('/');
        var apiKey = Environment.GetEnvironmentVariable("PROWLARR_API_KEY")?.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/search?query={Uri.EscapeDataString(query)}&type=search");
            req.Headers.Add("X-Api-Key", apiKey);
            using var resp = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                warnings.Add($"prowlarr: HTTP {(int)resp.StatusCode}");
                return;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var grouped = doc.RootElement.EnumerateArray()
                .Where(el => !string.Equals(el.TryGetProperty("indexer", out var ix) ? ix.GetString() : null, "AnimeKai", StringComparison.OrdinalIgnoreCase))
                .GroupBy(el => el.TryGetProperty("indexer", out var ix) ? (ix.GetString() ?? "prowlarr") : "prowlarr");

            foreach (var grp in grouped)
            {
                var qSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var aSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var hasDub = false;
                var hasSub = false;
                var sampleTitle = query;
                foreach (var el in grp)
                {
                    var t = el.TryGetProperty("title", out var te) ? (te.GetString() ?? string.Empty) : string.Empty;
                    sampleTitle = string.IsNullOrWhiteSpace(t) ? sampleTitle : t;
                    var (qs, aus, dub, sub) = ParseReleaseSignals(t);
                    foreach (var q in qs) qSet.Add(q);
                    foreach (var a in aus) aSet.Add(a);
                    hasDub |= dub;
                    hasSub |= sub;
                }

                matches.Add(new SourceAvailabilityMatch(
                    Source: grp.Key,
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
                    EpisodeCount: grp.Count(),
                    Score: hasDub ? 78 : 60,
                    Notes: $"{grp.Count()} releases on {grp.Key}"));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"prowlarr: {ex.Message}");
        }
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
