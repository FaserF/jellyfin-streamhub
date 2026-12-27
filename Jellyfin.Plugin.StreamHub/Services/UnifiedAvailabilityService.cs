using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Checks title availability, qualities, and real audio languages across ALL configured sources
/// (Jellyfin library, Seerr/Jellyseerr, Consumet proxy, and optional Prowlarr/streaming sources),
/// returning a uniform Seerr-style report and syncing status back to Seerr.
/// </summary>
public sealed partial class UnifiedAvailabilityService
{
    private const int MaxCacheEntries = 512;
    private static readonly TimeSpan PositiveCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, (DateTime At, TimeSpan Ttl, UnifiedAvailabilityReport Report)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<UnifiedAvailabilityReport>> InFlight = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex QualityRegex = new(@"\b(2160p|4k|1080p|720p|480p|360p|remux|bluray|web-?dl|webrip)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DualAudioRegex = new(@"\b(dual[- ]?audio|multi[- ]?audio|dubbed|eng(lish)?[.\s-]*dub|ger(man)?[.\s-]*dub|german[.\s_-]+dl|dl[.\s_-]+german)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SubtitleOnlyBlockRegex = new(@"\[\s*multiple\s+subtitle\s*\]|\bmulti[- ]?sub(s|title|titles)?\b|\bgersub\b|\bgerman\.sub\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BlockedReleaseRegex = new(@"(-sample\b|\blinetv\b|\bmweb\b|\bandremor\b|\blazyremux\b|\bfriday\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GermanAudioRegex = new(@"\b(german|deutsch|ger\.?dub|dl\.?ger|german\.dl)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EnglishAudioRegex = new(@"\b(english|eng\.?dub|dual[- ]?audio)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ILibraryManager? _libraryManager;
    private readonly HttpClient _httpClient;
    private readonly SeerrBridgeService? _seerrBridge;
    private readonly FilmSources? _filmSources;
    private readonly SourceRegistry? _sourceRegistry;
    private readonly ILogger<UnifiedAvailabilityService> _logger;

    public UnifiedAvailabilityService(
        IHttpClientFactory httpClientFactory,
        ILogger<UnifiedAvailabilityService> logger,
        ILibraryManager? libraryManager = null,
        SeerrBridgeService? seerrBridge = null,
        FilmSources? filmSources = null,
        SourceRegistry? sourceRegistry = null)
    {
        _httpClient = httpClientFactory.CreateClient();
        _logger = logger;
        _libraryManager = libraryManager;
        _seerrBridge = seerrBridge;
        _filmSources = filmSources;
        _sourceRegistry = sourceRegistry;
    }

    internal static string? ResolveProwlarrBaseUrl()
    {
        var envUrl = Environment.GetEnvironmentVariable("PROWLARR_URL")?.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(envUrl))
        {
            return envUrl;
        }

        // Fallback to standard Docker service DNS when PROWLARR_API_KEY is injected without PROWLARR_URL.
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PROWLARR_API_KEY"))
            ? "http://prowlarr:9696"
            : null;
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

        foreach (var id in UnifiedAvailabilityDirectAdapter.GetEnabledDirectIds(config, StreamingProviderKind.Film))
        {
            list.Add($"direct:{id}");
        }

        foreach (var id in UnifiedAvailabilityDirectAdapter.GetEnabledDirectIds(config, StreamingProviderKind.Anime))
        {
            var tag = $"direct:{id}";
            if (!list.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(tag);
            }
        }

        if (!string.IsNullOrWhiteSpace(ResolveProwlarrBaseUrl()) &&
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
        CancellationToken cancellationToken = default,
        string? altTitle = null,
        int? season = null,
        bool forceAll = false)
    {
        var config = configOverride ?? Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var normType = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
        var cacheKey = $"{normType}|{query.Trim().ToLowerInvariant()}|{altTitle?.Trim().ToLowerInvariant()}|{season}|{tmdbId}|{tvdbId}|{imdbId}|{forceAll}";
        if (!reportToSeerr && Cache.TryGetValue(cacheKey, out var cached) && (DateTime.UtcNow - cached.At) < cached.Ttl)
        {
            return cached.Report;
        }

        if (!reportToSeerr)
        {
            return await InFlight.GetOrAdd(
                cacheKey,
                _ => CheckAllSourcesCoreAsync(query, normType, tmdbId, tvdbId, imdbId, false, config, altTitle, season, forceAll, cacheKey, CancellationToken.None))
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return await CheckAllSourcesCoreAsync(query, normType, tmdbId, tvdbId, imdbId, true, config, altTitle, season, forceAll, cacheKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task<UnifiedAvailabilityReport> CheckAllSourcesCoreAsync(
        string query,
        string normType,
        string? tmdbId,
        string? tvdbId,
        string? imdbId,
        bool reportToSeerr,
        PluginConfiguration config,
        string? altTitle,
        int? season,
        bool forceAll,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        try
        {
            var sourcesChecked = ListConfiguredSources(config);
            var warnings = new ConcurrentBag<string>();
            var matches = new ConcurrentBag<SourceAvailabilityMatch>();

            // Phase 1: fast local + Seerr + Consumet + enabled direct providers (Dexter, Zoko, AnimeGG, AnimeHeaven, etc.)
            var phase1 = new List<Task>
            {
                CheckJellyfinLibrarySafeAsync(query, normType, tmdbId, tvdbId, imdbId, matches, warnings),
                Task.Run(() => UnifiedAvailabilityProviders.CheckEmbyProfiles(query, normType, matches, warnings), cancellationToken),
            };

            if (sourcesChecked.Contains("seerr", StringComparer.OrdinalIgnoreCase))
            {
                phase1.Add(CheckSeerrSafeAsync(query, normType, tmdbId, config, matches, warnings, cancellationToken));
            }

            if (sourcesChecked.Contains("consumet", StringComparer.OrdinalIgnoreCase))
            {
                phase1.Add(CheckConsumetSafeAsync(query, altTitle, normType, config, matches, warnings, cancellationToken));
            }

            if (_filmSources is not null)
            {
                phase1.Add(UnifiedAvailabilityDirectAdapter.CheckFilmSourcesAsync(
                    _filmSources, query, normType, tmdbId, season, config, matches, warnings, cancellationToken));
            }

            if (_sourceRegistry is not null)
            {
                phase1.Add(UnifiedAvailabilityDirectAdapter.CheckDirectAnimeSourcesAsync(
                    _sourceRegistry, query, altTitle, normType, config, matches, warnings, cancellationToken));
            }

            await Task.WhenAll(phase1).ConfigureAwait(false);

            // Phase 2: scoped Prowlarr search only when needed (no preferred DE/EN dub at >=1080p yet, or forceAll=true).
            var hasCutoffDub = matches.Any(m =>
                m.Available && m.HasDub &&
                m.AudioLanguages.Any(l => l is "deu" or "ger" or "de" or "eng" or "en") &&
                m.Qualities.Any(q => RankQuality(q) >= 40));
            if (sourcesChecked.Contains("prowlarr", StringComparer.OrdinalIgnoreCase) && (forceAll || !hasCutoffDub))
            {
                await CheckProwlarrSafeAsync(query, altTitle, season, normType, matches, warnings, cancellationToken).ConfigureAwait(false);
            }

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

        var now = DateTime.UtcNow;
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
            Warnings: warnings.ToList(),
            CheckedAtUtc: now);

        var ttl = ordered.Count > 0 ? PositiveCacheTtl : NegativeCacheTtl;
        Cache[cacheKey] = (now, ttl, report);
        TrimCacheIfNeeded(now);
        return report;
        }
        finally
        {
            InFlight.TryRemove(cacheKey, out _);
        }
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

    private static void TrimCacheIfNeeded(DateTime now)
    {
        if (Cache.Count <= MaxCacheEntries)
        {
            return;
        }

        var cutoff = now - NegativeCacheTtl;
        foreach (var kv in Cache)
        {
            if (kv.Value.At < cutoff)
            {
                Cache.TryRemove(kv.Key, out _);
            }
        }

        if (Cache.Count > MaxCacheEntries)
        {
            foreach (var kv in Cache.OrderBy(x => x.Value.At).Take(Cache.Count - MaxCacheEntries))
            {
                Cache.TryRemove(kv.Key, out _);
            }
        }
    }
}
