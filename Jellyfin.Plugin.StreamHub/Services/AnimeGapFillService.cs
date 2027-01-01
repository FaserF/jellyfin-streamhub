using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Scans all Jellyfin TV/Anime libraries and fills missing episodes (including Season 0 specials
/// and early AnimeKai releases) as well as optional English dubs directly into target series folders,
/// automatically removing filled .strm files once a higher-priority library provides them.
/// </summary>
public sealed partial class AnimeGapFillService
{
    public const string FillTag = "[AnimeKai-Fill]";
    public const string EnDubTag = "[AnimeKai-EN-Dub]";

    private static readonly Regex SeasonEpRegex = new(@"S(\d{1,3})E(\d{1,4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AudioLangRegex = new(
        @"<audio\b[^>]*>(?:(?!</audio>).)*?<language>\s*(eng|en|deu|ger|de)\s*</language>(?:(?!</audio>).)*?</audio>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex GenericEpisodeTitleRegex = new(@"^Episode\s+\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm", ".wmv", ".strm"
    };

    private static readonly ConcurrentDictionary<string, (DateTime FetchedUtc, List<(int SeasonNumber, ConsumetAnimeInfo Info)> Seasons)> InfoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime FetchedUtc, bool HasDub)> DubProbeCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly ILibraryManager _libraryManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AnimeGapFillService> _logger;

    public AnimeGapFillService(
        ILibraryManager libraryManager,
        IHttpClientFactory httpClientFactory,
        ILogger<AnimeGapFillService> logger)
    {
        _libraryManager = libraryManager;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public sealed record GapFillSummary(int AddedFills, int AddedEnDubs, int RemovedResolvedFills, int RemovedResolvedEnDubs);

    public async Task<GapFillSummary> RunAsync(PluginConfiguration config, CancellationToken cancellationToken = default)
    {
        var seriesList = LibraryQueryHelper.GetItemsPaged(
            _libraryManager,
            new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Recursive = true,
                IsVirtualItem = false
            }).OfType<Series>().Where(s => !string.IsNullOrWhiteSpace(s.Path) && Directory.Exists(s.Path)).ToList();

        var removedFills = 0;
        var removedDubs = 0;
        var tvRoots = seriesList
            .Select(s => Path.GetDirectoryName(s.Path!))
            .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var series in seriesList)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (rf, rd) = CleanupResolvedFills(series.Path!);
            removedFills += rf;
            removedDubs += rd;
            removedFills += CleanupCrossRootDuplicateStrms(series, tvRoots, config);
        }

        if ((!config.EnableAnimeKaiGlobalGapFill && !config.EnableAnimeKaiEnDubSupplement) ||
            string.IsNullOrWhiteSpace(config.ConsumetApiUrl) ||
            config.ConsumetApiUrl.Contains("api.consumet.org", StringComparison.OrdinalIgnoreCase))
        {
            return new GapFillSummary(0, 0, removedFills, removedDubs);
        }

        var baseUrl = config.ConsumetApiUrl.Trim().TrimEnd('/') + "/";
        var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.Trim().ToLowerInvariant();
        var excludedTokens = ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);

        var http = _httpClientFactory.CreateClient("Consumet");
        var addedFills = 0;
        var addedDubs = 0;
        using var gate = new SemaphoreSlim(4, 4);

        var candidates = seriesList
            .Where(s => IsAnimeCandidate(s) && !ConsumetLibraryHygieneHelper.IsExcludedMatch(
                excludedTokens,
                s.Name,
                Path.GetFileName(s.Path?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))))
            .ToList();

        var tasks = candidates.Select(async series =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var existing = IndexNonFillEpisodes(series.Path!);
                if (!NeedsGapOrDubCheck(series, existing, config))
                {
                    return;
                }

                var matchedSeasons = await FindMatchingSeasonInfosAsync(http, baseUrl, provider, series, existing.Keys.Select(k => k.Season).Distinct().ToList(), config.ConsumetProxyApiKey, cancellationToken).ConfigureAwait(false);
                if (matchedSeasons.Count == 0)
                {
                    return;
                }

                var safeSeriesName = SanitizeFileName(series.Name ?? "Anime");
                foreach (var (matchedSeasonNum, info) in matchedSeasons)
                {
                    if (info.Episodes == null || info.Episodes.Count == 0)
                    {
                        continue;
                    }

                    if (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, info.GetPrimaryTitle(), info.Id))
                    {
                        _logger.LogInformation("Skipping gap-fill for excluded Consumet match {Title} ({Id}).", info.GetPrimaryTitle(), info.Id);
                        continue;
                    }

                    if (StreamHubPolicyGate.ShouldBlockYear(config, series.ProductionYear, isExplicitSeerrRequest: false))
                    {
                        _logger.LogInformation(
                            "Skipping gap-fill for {Title} ({Year}): below MinYear {MinYear}.",
                            series.Name,
                            series.ProductionYear,
                            StreamHubPolicyGate.ResolveEffectiveMinYear(config));
                        return;
                    }

                    var stopProbingDubs = !config.EnableAnimeKaiEnDubSupplement ||
                                          info.HasDub == false ||
                                          string.Equals(info.SubOrDub, "sub", StringComparison.OrdinalIgnoreCase);
                    var sawAnyDub = false;
                    var consecutiveNoDub = 0;

                    foreach (var ep in info.Episodes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(ep.Id))
                        {
                            continue;
                        }

                        var (seasonNum, epNum) = ResolveEpisodeSeasonAndNumber(ep, matchedSeasonNum);
                        if (seasonNum == 0 && !config.EnableAnimeKaiSpecialsFill)
                        {
                            continue;
                        }

                        if (epNum <= 0)
                        {
                            continue;
                        }

                        var key = (seasonNum, epNum);
                        var seasonDir = Path.Combine(series.Path!, seasonNum == 0 ? "Season 00" : $"Season {seasonNum:D2}");
                        var epTitle = !string.IsNullOrWhiteSpace(ep.Title) ? SanitizeFileName(ep.Title) : $"Episode {epNum}";
                        var baseStrmUrl = ConsumetMetadataEnricher.BuildConsumetStrmUrl(ep.Id, baseUrl, provider, config.PublicServerUrl);

                        if (!existing.TryGetValue(key, out var existingInfo))
                        {
                            if (!config.EnableAnimeKaiGlobalGapFill)
                            {
                                continue;
                            }

                            Directory.CreateDirectory(seasonDir);
                            var strmPath = Path.Combine(seasonDir, $"{BuildEpisodeFileStem(safeSeriesName, seasonNum, epNum, ep.Title, FillTag)}.strm");
                            await WriteEpisodeNfoIfMissingAsync(Path.ChangeExtension(strmPath, ".nfo"), epTitle, seasonNum, epNum, ep.Description, cancellationToken).ConfigureAwait(false);
                            if (await AnimeStorageLinker.WriteIfChangedAsync(strmPath, baseStrmUrl, cancellationToken).ConfigureAwait(false))
                            {
                                Interlocked.Increment(ref addedFills);
                            }
                        }
                        else if (config.EnableAnimeKaiEnDubSupplement && !existingInfo.HasEnglishAudio && !stopProbingDubs)
                        {
                            var dubStrmPath = Path.Combine(seasonDir, $"{BuildEpisodeFileStem(safeSeriesName, seasonNum, epNum, ep.Title, EnDubTag)}.strm");
                            if (File.Exists(dubStrmPath))
                            {
                                continue;
                            }

                            var dubCacheKey = $"{info.Id}:{ep.Id}";
                            bool epHasDub;
                            if (DubProbeCache.TryGetValue(dubCacheKey, out var cachedDub) &&
                                (DateTime.UtcNow - cachedDub.FetchedUtc) < TimeSpan.FromHours(6))
                            {
                                epHasDub = cachedDub.HasDub;
                            }
                            else
                            {
                                var watch = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(http, baseStrmUrl, config.ConsumetApiUrl, _logger, cancellationToken).ConfigureAwait(false);
                                if (watch == null)
                                {
                                    // Transient failure: skip without caching so next run retries.
                                    continue;
                                }

                                epHasDub = !string.IsNullOrWhiteSpace(watch.DubUrl);
                                DubProbeCache[dubCacheKey] = (DateTime.UtcNow, epHasDub);
                                if (DubProbeCache.Count > 2048)
                                {
                                    var cutoff = DateTime.UtcNow.AddHours(-6);
                                    foreach (var kv in DubProbeCache) if (kv.Value.FetchedUtc < cutoff) DubProbeCache.TryRemove(kv.Key, out _);
                                    if (DubProbeCache.Count > 2048) foreach (var kv in DubProbeCache.OrderBy(x => x.Value.FetchedUtc).Take(DubProbeCache.Count - 2048)) DubProbeCache.TryRemove(kv.Key, out _);
                                }
                            }

                            if (epHasDub)
                            {
                                sawAnyDub = true;
                                consecutiveNoDub = 0;
                            }
                            else
                            {
                                consecutiveNoDub++;
                                if (!sawAnyDub || consecutiveNoDub >= 2)
                                {
                                    stopProbingDubs = true;
                                }

                                continue;
                            }

                            Directory.CreateDirectory(seasonDir);
                            var sep = baseStrmUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
                            var dubUrl = $"{baseStrmUrl}{sep}category=dub";
                            await WriteEpisodeNfoIfMissingAsync(Path.ChangeExtension(dubStrmPath, ".nfo"), $"{epTitle} (EN Dub)", seasonNum, epNum, ep.Description, cancellationToken).ConfigureAwait(false);
                            if (await AnimeStorageLinker.WriteIfChangedAsync(dubStrmPath, dubUrl, cancellationToken).ConfigureAwait(false))
                            {
                                Interlocked.Increment(ref addedDubs);
                            }
                        }
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (addedFills > 0 || addedDubs > 0 || removedFills > 0 || removedDubs > 0)
        {
            _logger.LogInformation(
                "AnimeKai Gap-Fill: +{Fills} missing episodes, +{Dubs} EN dubs, -{RemovedFills} resolved fills, -{RemovedDubs} resolved EN dubs.",
                addedFills, addedDubs, removedFills, removedDubs);
        }

        return new GapFillSummary(addedFills, addedDubs, removedFills, removedDubs);
    }

    internal static string BuildEpisodeFileStem(string safeSeriesName, int seasonNum, int epNum, string? rawTitle, string tag)
    {
        var trimmed = rawTitle?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || GenericEpisodeTitleRegex.IsMatch(trimmed))
        {
            return $"{safeSeriesName} - S{seasonNum:D2}E{epNum:D2} {tag}";
        }

        return $"{safeSeriesName} - S{seasonNum:D2}E{epNum:D2} - {SanitizeFileName(trimmed)} {tag}";
    }

    internal static bool IsNativeStreamHubDualAudioStrm(string filePath)
    {
        if (!filePath.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var url = File.ReadAllText(filePath);
            return url.Contains("/AnimeKai/Stream/", StringComparison.OrdinalIgnoreCase) ||
                   url.Contains("/AnimeKai/ConsumetHls/", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static bool PruneEmptyAnimeKaiShowDir(string showDir)
    {
        if (string.IsNullOrWhiteSpace(showDir) || !Directory.Exists(showDir))
        {
            return false;
        }

        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(showDir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                if (!Directory.EnumerateFiles(subDir, "*.*", SearchOption.AllDirectories)
                        .Any(f => MediaExtensions.Contains(Path.GetExtension(f))))
                {
                    Directory.Delete(subDir, recursive: true);
                }
            }

            if (!Directory.EnumerateFiles(showDir, "*.*", SearchOption.AllDirectories)
                    .Any(f => MediaExtensions.Contains(Path.GetExtension(f))))
            {
                Directory.Delete(showDir, recursive: true);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore transient lock or permission error
        }

        return false;
    }

    public static (int RemovedFills, int RemovedEnDubs) CleanupResolvedFills(string seriesDir)
    {
        if (string.IsNullOrWhiteSpace(seriesDir) || !Directory.Exists(seriesDir))
        {
            return (0, 0);
        }

        var existing = IndexNonFillEpisodes(seriesDir);
        var removedFills = 0;
        var removedDubs = 0;

        foreach (var file in Directory.EnumerateFiles(seriesDir, "*.strm", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(file);
            var isFill = fileName.Contains(FillTag, StringComparison.OrdinalIgnoreCase);
            var isEnDub = fileName.Contains(EnDubTag, StringComparison.OrdinalIgnoreCase);
            if (!isFill && !isEnDub)
            {
                continue;
            }

            var match = SeasonEpRegex.Match(fileName);
            if (!match.Success ||
                !int.TryParse(match.Groups[1].Value, out var s) ||
                !int.TryParse(match.Groups[2].Value, out var e))
            {
                continue;
            }

            if (existing.TryGetValue((s, e), out var info))
            {
                if (isFill)
                {
                    DeleteFileAndNfo(file);
                    removedFills++;
                }
                else if (isEnDub && info.HasEnglishAudio)
                {
                    DeleteFileAndNfo(file);
                    removedDubs++;
                }
            }
        }

        return (removedFills, removedDubs);
    }

}
