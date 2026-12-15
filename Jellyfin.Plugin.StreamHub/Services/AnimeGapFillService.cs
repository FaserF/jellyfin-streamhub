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
public sealed class AnimeGapFillService
{
    public const string FillTag = "[AnimeKai-Fill]";
    public const string EnDubTag = "[AnimeKai-EN-Dub]";

    private static readonly Regex SeasonEpRegex = new(@"S(\d{1,3})E(\d{1,4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AudioLangRegex = new(@"<language>\s*(eng|en|deu|ger|de)\s*</language>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm", ".wmv", ".strm"
    };

    private static readonly ConcurrentDictionary<string, (DateTime FetchedUtc, ConsumetAnimeInfo? Info)> InfoCache = new(StringComparer.OrdinalIgnoreCase);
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
        var seriesList = _libraryManager.GetItemList(new InternalItemsQuery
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
        var excludedTokens = (config.ConsumetExcludedShows ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var http = _httpClientFactory.CreateClient("Consumet");
        var addedFills = 0;
        var addedDubs = 0;
        using var gate = new SemaphoreSlim(4, 4);

        var candidates = seriesList
            .Where(s => IsAnimeCandidate(s) && !ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, s.Name ?? string.Empty))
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

                var info = await FindMatchingAnimeInfoAsync(http, baseUrl, provider, series, cancellationToken).ConfigureAwait(false);
                if (info?.Episodes == null || info.Episodes.Count == 0)
                {
                    return;
                }

                var safeSeriesName = SanitizeFileName(series.Name ?? "Anime");
                bool? seriesHasDub = null;
                if (config.EnableAnimeKaiEnDubSupplement)
                {
                    if (info.HasDub.HasValue)
                    {
                        seriesHasDub = info.HasDub.Value;
                    }
                    else if (!string.IsNullOrWhiteSpace(info.SubOrDub) &&
                             (info.SubOrDub.Equals("both", StringComparison.OrdinalIgnoreCase) ||
                              info.SubOrDub.Equals("dub", StringComparison.OrdinalIgnoreCase)))
                    {
                        seriesHasDub = true;
                    }
                    else if (DubProbeCache.TryGetValue(info.Id, out var cachedDub) &&
                             (DateTime.UtcNow - cachedDub.FetchedUtc) < TimeSpan.FromHours(6))
                    {
                        seriesHasDub = cachedDub.HasDub;
                    }
                }

                foreach (var ep in info.Episodes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(ep.Id))
                    {
                        continue;
                    }

                    var (seasonNum, epNum) = ResolveEpisodeSeasonAndNumber(ep);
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
                        var strmPath = Path.Combine(seasonDir, $"{safeSeriesName} - S{seasonNum:D2}E{epNum:D2} - {epTitle} {FillTag}.strm");
                        if (await AnimeStorageLinker.WriteIfChangedAsync(strmPath, baseStrmUrl, cancellationToken).ConfigureAwait(false))
                        {
                            await WriteEpisodeNfoIfMissingAsync(Path.ChangeExtension(strmPath, ".nfo"), epTitle, seasonNum, epNum, ep.Description, cancellationToken).ConfigureAwait(false);
                            Interlocked.Increment(ref addedFills);
                        }
                    }
                    else if (config.EnableAnimeKaiEnDubSupplement && !existingInfo.HasEnglishAudio && seriesHasDub != false)
                    {
                        var dubStrmPath = Path.Combine(seasonDir, $"{safeSeriesName} - S{seasonNum:D2}E{epNum:D2} - {epTitle} {EnDubTag}.strm");
                        if (File.Exists(dubStrmPath))
                        {
                            continue;
                        }

                        // Probe at most ONCE per series (cached 6h) instead of hitting Consumet for every episode
                        if (!seriesHasDub.HasValue)
                        {
                            var watch = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(http, baseStrmUrl, config.ConsumetApiUrl, _logger, cancellationToken).ConfigureAwait(false);
                            seriesHasDub = !string.IsNullOrWhiteSpace(watch?.DubUrl);
                            DubProbeCache[info.Id] = (DateTime.UtcNow, seriesHasDub.Value);
                            if (!seriesHasDub.Value)
                            {
                                continue;
                            }
                        }

                        Directory.CreateDirectory(seasonDir);
                        var sep = baseStrmUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
                        var dubUrl = $"{baseStrmUrl}{sep}category=dub";
                        if (await AnimeStorageLinker.WriteIfChangedAsync(dubStrmPath, dubUrl, cancellationToken).ConfigureAwait(false))
                        {
                            await WriteEpisodeNfoIfMissingAsync(Path.ChangeExtension(dubStrmPath, ".nfo"), $"{epTitle} (EN Dub)", seasonNum, epNum, ep.Description, cancellationToken).ConfigureAwait(false);
                            Interlocked.Increment(ref addedDubs);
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

    internal static int CleanupCrossRootDuplicateStrms(
        Series series,
        IReadOnlyList<string?> tvRoots,
        PluginConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(series.Path) || !Directory.Exists(series.Path))
        {
            return 0;
        }

        var existing = IndexNonFillEpisodes(series.Path);
        if (existing.Count == 0)
        {
            return 0;
        }

        var animekaiRoot = AnimeStorageLinker.ResolveTvStorageRoot(
            !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? config.DedicatedStoragePath : "/data/animekai");
        var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(animekaiRoot))
        {
            candidateRoots.Add(animekaiRoot);
        }

        foreach (var r in tvRoots)
        {
            if (!string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            {
                candidateRoots.Add(r);
            }
        }

        var seriesFolderName = Path.GetFileName(series.Path);
        var cleanSeriesKey = NormalizeShowKey(series.Name ?? seriesFolderName);
        var removed = 0;

        foreach (var root in candidateRoots)
        {
            string? siblingDir = null;
            var directMatch = Path.Combine(root, seriesFolderName);
            if (Directory.Exists(directMatch) && !string.Equals(directMatch, series.Path, StringComparison.OrdinalIgnoreCase))
            {
                siblingDir = directMatch;
            }
            else if (!string.IsNullOrWhiteSpace(cleanSeriesKey))
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    if (!string.Equals(dir, series.Path, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(NormalizeShowKey(Path.GetFileName(dir)), cleanSeriesKey, StringComparison.OrdinalIgnoreCase))
                    {
                        siblingDir = dir;
                        break;
                    }
                }
            }

            if (siblingDir == null)
            {
                continue;
            }

            foreach (var strm in Directory.EnumerateFiles(siblingDir, "*.strm", SearchOption.AllDirectories))
            {
                var fileName = Path.GetFileName(strm);
                if (fileName.Contains(EnDubTag, StringComparison.OrdinalIgnoreCase))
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

                if (existing.ContainsKey((s, e)))
                {
                    DeleteFileAndNfo(strm);
                    removed++;
                }
            }
        }

        return removed;
    }

    private static string NormalizeShowKey(string raw)
    {
        var stripped = Regex.Replace(raw, @"\s*\(\d{4}\)\s*$", string.Empty);
        return new string(stripped.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    public static Dictionary<(int Season, int Episode), (string FilePath, bool HasEnglishAudio)> IndexNonFillEpisodes(string seriesDir)
    {
        var map = new Dictionary<(int Season, int Episode), (string FilePath, bool HasEnglishAudio)>();
        if (string.IsNullOrWhiteSpace(seriesDir) || !Directory.Exists(seriesDir))
        {
            return map;
        }

        foreach (var file in Directory.EnumerateFiles(seriesDir, "*.*", SearchOption.AllDirectories))
        {
            if (!MediaExtensions.Contains(Path.GetExtension(file)))
            {
                continue;
            }

            var fileName = Path.GetFileName(file);
            if (fileName.Contains(FillTag, StringComparison.OrdinalIgnoreCase) ||
                fileName.Contains(EnDubTag, StringComparison.OrdinalIgnoreCase))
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

            var hasEng = HasEnglishAudioInNfo(Path.ChangeExtension(file, ".nfo"));
            if (!map.TryGetValue((s, e), out var prev) || (!prev.HasEnglishAudio && hasEng))
            {
                map[(s, e)] = (file, hasEng);
            }
        }

        return map;
    }

    public static (int Season, int Episode) ResolveEpisodeSeasonAndNumber(ConsumetEpisode ep)
    {
        if (ep.IsFiller == false && ep.SeasonNumber is 0)
        {
            return (0, ep.Number);
        }

        var season = ep.SeasonNumber is > 0 ? ep.SeasonNumber.Value : 1;
        if (!string.IsNullOrWhiteSpace(ep.Title) &&
            (ep.Title.Contains("OVA", StringComparison.OrdinalIgnoreCase) ||
             ep.Title.Contains("Special", StringComparison.OrdinalIgnoreCase) ||
             ep.Title.Contains("OAD", StringComparison.OrdinalIgnoreCase)) &&
            ep.Number <= 0)
        {
            return (0, 1);
        }

        return (season, ep.Number);
    }

    public static bool HasEnglishAudioInNfo(string nfoPath)
    {
        try
        {
            if (!File.Exists(nfoPath))
            {
                return false;
            }

            var text = File.ReadAllText(nfoPath);
            return AudioLangRegex.IsMatch(text);
        }
        catch
        {
            return false;
        }
    }

    private static bool NeedsGapOrDubCheck(
        Series series,
        IReadOnlyDictionary<(int Season, int Episode), (string FilePath, bool HasEnglishAudio)> existing,
        PluginConfiguration config)
    {
        if (existing.Count == 0 || series.Status == MediaBrowser.Model.Entities.SeriesStatus.Continuing)
        {
            return true;
        }

        if (config.EnableAnimeKaiEnDubSupplement && existing.Values.Any(v => !v.HasEnglishAudio))
        {
            return true;
        }

        if (config.EnableAnimeKaiSpecialsFill && !existing.Keys.Any(k => k.Season == 0))
        {
            return true;
        }

        foreach (var group in existing.Keys.Where(k => k.Season > 0).GroupBy(k => k.Season))
        {
            var nums = group.Select(k => k.Episode).OrderBy(n => n).ToList();
            if (nums[0] > 1 || nums.Count < nums[^1] || (group.Key == 1 && nums.Count < 12))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAnimeCandidate(Series series)
    {
        var genres = series.Genres ?? Array.Empty<string>();
        var tags = series.Tags ?? Array.Empty<string>();
        return genres.Any(g => g.Contains("Anime", StringComparison.OrdinalIgnoreCase) || g.Contains("Animation", StringComparison.OrdinalIgnoreCase)) ||
               tags.Any(t => t.Contains("Anime", StringComparison.OrdinalIgnoreCase)) ||
               string.Equals(series.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase) ||
               (series.Path?.Contains("anime", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private async Task<ConsumetAnimeInfo?> FindMatchingAnimeInfoAsync(
        HttpClient http,
        string baseUrl,
        string provider,
        Series series,
        CancellationToken ct)
    {
        var cacheKey = $"{provider}:{(series.Name ?? string.Empty).Trim().ToLowerInvariant()}";
        if (InfoCache.TryGetValue(cacheKey, out var cached) && (DateTime.UtcNow - cached.FetchedUtc).TotalHours < 6)
        {
            return cached.Info;
        }

        try
        {
            var queries = new[] { series.Name, series.OriginalTitle }
                .Where(q => !string.IsNullOrWhiteSpace(q))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2);

            foreach (var q in queries)
            {
                var searchUrl = $"{baseUrl}anime/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(q!)}";
                using var resp = await http.GetAsync(searchUrl, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    continue;
                }

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var item in results.EnumerateArray().Take(3))
                {
                    var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    var infoUrl = $"{baseUrl}anime/{Uri.EscapeDataString(provider)}/info/{Uri.EscapeDataString(id)}";
                    using var infoResp = await http.GetAsync(infoUrl, ct).ConfigureAwait(false);
                    if (!infoResp.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    var infoJson = await infoResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var info = JsonSerializer.Deserialize<ConsumetAnimeInfo>(infoJson);
                    if (info?.Episodes is { Count: > 0 })
                    {
                        InfoCache[cacheKey] = (DateTime.UtcNow, info);
                        return info;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "AnimeKai gap-fill lookup failed for {Series}", series.Name);
        }

        InfoCache[cacheKey] = (DateTime.UtcNow, null);
        return null;
    }

    private static async Task WriteEpisodeNfoIfMissingAsync(
        string nfoPath,
        string title,
        int season,
        int episode,
        string? description,
        CancellationToken ct)
    {
        if (File.Exists(nfoPath))
        {
            return;
        }

        var plotXml = !string.IsNullOrWhiteSpace(description)
            ? $"\n  <plot>{WebUtility.HtmlEncode(description.Trim())}</plot>"
            : "\n  <lockdata>false</lockdata>";
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<episodedetails>\n  <title>{WebUtility.HtmlEncode(title)}</title>\n  <season>{season}</season>\n  <episode>{episode}</episode>{plotXml}\n</episodedetails>\n";
        await File.WriteAllTextAsync(nfoPath, xml, ct).ConfigureAwait(false);
    }

    private static void DeleteFileAndNfo(string strmPath)
    {
        try
        {
            if (File.Exists(strmPath)) File.Delete(strmPath);
            var nfo = Path.ChangeExtension(strmPath, ".nfo");
            if (File.Exists(nfo)) File.Delete(nfo);
        }
        catch
        {
            // Ignore transient lock
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
    }
}
