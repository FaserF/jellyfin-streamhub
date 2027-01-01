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

public sealed partial class AnimeGapFillService
{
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
        var normAnimekai = animekaiRoot.Replace('\\', '/').TrimEnd('/');
        var normSeriesPath = series.Path.Replace('\\', '/').TrimEnd('/');

        // Never let a StreamHub (.strm) folder delete episodes from canonical /data/tv or Emby federated roots.
        if (!string.IsNullOrWhiteSpace(normAnimekai) &&
            normSeriesPath.StartsWith(normAnimekai + "/", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        // Only prune duplicate .strm files inside the lower-priority StreamHub animekaiRoot;
        // never delete gap-fill or [EmbyEpisode-*] .strm files out of canonical /data/tv or Emby roots.
        if (string.IsNullOrWhiteSpace(animekaiRoot) || !Directory.Exists(animekaiRoot))
        {
            return 0;
        }

        var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { animekaiRoot };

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
                if (fileName.Contains(EnDubTag, StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase))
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

            if (removed > 0)
            {
                PruneEmptyAnimeKaiShowDir(siblingDir);
            }
        }

        return removed;
    }

    internal static string NormalizeShowKey(string raw)
    {
        var noTags = Regex.Replace(raw ?? string.Empty, @"\[[^\]]*\]", string.Empty);
        var stripped = Regex.Replace(noTags.Trim(), @"\s*\(\d{4}\)\s*$", string.Empty);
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

            var hasEng = HasEnglishAudioInNfo(Path.ChangeExtension(file, ".nfo")) ||
                         IsNativeStreamHubDualAudioStrm(file);
            if (!map.TryGetValue((s, e), out var prev) || (!prev.HasEnglishAudio && hasEng))
            {
                map[(s, e)] = (file, hasEng);
            }
        }

        return map;
    }

    public static (int Season, int Episode) ResolveEpisodeSeasonAndNumber(ConsumetEpisode ep, int defaultSeason = 1)
    {
        if (ep.IsFiller == false && ep.SeasonNumber is 0)
        {
            return (0, ep.Number);
        }

        var fallbackSeason = defaultSeason > 0 ? defaultSeason : 1;
        var season = ep.SeasonNumber is > 0 ? ep.SeasonNumber.Value : fallbackSeason;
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
        PluginConfiguration config) =>
        ShouldCheckSeriesForGaps(series.Status, existing, config.EnableAnimeKaiEnDubSupplement, config.EnableAnimeKaiSpecialsFill);

    internal static bool ShouldCheckSeriesForGaps(
        SeriesStatus? status,
        IReadOnlyDictionary<(int Season, int Episode), (string FilePath, bool HasEnglishAudio)> existing,
        bool enableEnDubSupplement,
        bool enableSpecialsFill)
    {
        if (existing.Count == 0 || status == SeriesStatus.Continuing)
        {
            return true;
        }

        if (enableEnDubSupplement && existing.Values.Any(v => !v.HasEnglishAudio))
        {
            return true;
        }

        if (enableSpecialsFill && !existing.Keys.Any(k => k.Season == 0))
        {
            return true;
        }

        foreach (var group in existing.Keys.Where(k => k.Season > 0).GroupBy(k => k.Season))
        {
            var nums = group.Select(k => k.Episode).OrderBy(n => n).ToList();
            // Check any season >= 1 with fewer than 12 episodes (e.g. Emby-federated shows marked Ended mid-cour).
            if (nums[0] > 1 || nums.Count < nums[^1] || nums.Count < 12)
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

    private static readonly Regex SeasonSuffixRx = new(
        @"(?:\s*[:\-–—]?\s*(?:season|s)\s*(\d{1,2})\b|\s+(\d{1,2})(?:st|nd|rd|th)\s+season\b)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonRegularEntryRx = new(
        @"\b(movie|recap|specials?|ova|oad)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string BuildConsumetSearchUrl(string baseUrl, string provider, string query) =>
        $"{baseUrl.Trim().TrimEnd('/')}/anime/{Uri.EscapeDataString(provider)}/search/{Uri.EscapeDataString(query)}";

    internal static string BuildConsumetInfoUrl(string baseUrl, string provider, string id) =>
        $"{baseUrl.Trim().TrimEnd('/')}/anime/{Uri.EscapeDataString(provider)}/info/{Uri.EscapeDataString(id)}";

    internal static (string BaseTitle, int SeasonNumber) ParseSeasonAndBaseTitle(string rawTitle)
    {
        var decoded = WebUtility.HtmlDecode(rawTitle ?? string.Empty).Trim();
        var m = SeasonSuffixRx.Match(decoded);
        if (!m.Success)
        {
            return (decoded, 1);
        }

        var numStr = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value : m.Groups[2].Value;
        var season = int.TryParse(numStr, out var s) && s > 0 ? s : 1;
        var baseTitle = decoded[..m.Index].Trim(' ', ':', '-', '–', '—');
        return (string.IsNullOrWhiteSpace(baseTitle) ? decoded : baseTitle, season);
    }

    internal static bool IsMatchingSeriesTitle(string candidateTitle, string? seriesName, string? originalTitle)
    {
        if (string.IsNullOrWhiteSpace(candidateTitle) || NonRegularEntryRx.IsMatch(candidateTitle))
        {
            return false;
        }

        var (baseTitle, _) = ParseSeasonAndBaseTitle(candidateTitle);
        var candKey = NormalizeShowKey(baseTitle);
        if (candKey.Length < 2)
        {
            return false;
        }

        foreach (var target in new[] { seriesName, originalTitle })
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                continue;
            }

            if (string.Equals(candKey, NormalizeShowKey(target), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<List<(int SeasonNumber, ConsumetAnimeInfo Info)>> FindMatchingSeasonInfosAsync(
        HttpClient http,
        string baseUrl,
        string provider,
        Series series,
        IReadOnlyList<int> existingSeasons,
        string? proxyApiKey,
        CancellationToken ct)
    {
        var cacheKey = $"{provider}:{(series.Name ?? string.Empty).Trim().ToLowerInvariant()}:{string.Join(',', existingSeasons.Where(s => s > 0).OrderBy(s => s))}";
        if (InfoCache.TryGetValue(cacheKey, out var cached) && (DateTime.UtcNow - cached.FetchedUtc).TotalHours < 6)
        {
            return cached.Seasons;
        }

        var results = new List<(int SeasonNumber, ConsumetAnimeInfo Info)>();
        var seasonToId = new Dictionary<int, string>();
        var hadTransientError = false;

        try
        {
            var queries = new List<string>();
            if (!string.IsNullOrWhiteSpace(series.Name)) queries.Add(series.Name.Trim());
            if (!string.IsNullOrWhiteSpace(series.OriginalTitle) && !string.Equals(series.OriginalTitle.Trim(), series.Name?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                queries.Add(series.OriginalTitle.Trim());
            }

            // Targeted Season N queries guarantee split-season anime (e.g. Blue Box Season 2) are found even if base search buries them.
            var extraSeasons = existingSeasons.Where(s => s >= 2).Distinct().OrderBy(s => s).Take(4).ToList();
            async Task SearchAndCollectAsync(string query, int? requiredSeason)
            {
                var searchUrl = BuildConsumetSearchUrl(baseUrl, provider, query);
                using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                    http, searchUrl, cancellationToken: ct, apiKey: proxyApiKey).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (int)resp.StatusCode >= 500)
                    {
                        hadTransientError = true;
                        _logger.LogWarning("Consumet gap-fill search returned HTTP {Code} for {Query} ({Provider}).", (int)resp.StatusCode, query, provider);
                    }
                    return;
                }

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("results", out var resEl) || resEl.ValueKind != JsonValueKind.Array)
                {
                    return;
                }

                foreach (var item in resEl.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
                    {
                        continue;
                    }

                    if (!IsMatchingSeriesTitle(title, series.Name, series.OriginalTitle))
                    {
                        continue;
                    }

                    var (_, parsedSeason) = ParseSeasonAndBaseTitle(title);
                    if (requiredSeason.HasValue && parsedSeason != requiredSeason.Value)
                    {
                        continue;
                    }

                    seasonToId.TryAdd(parsedSeason, id);
                }
            }

            foreach (var q in queries.Take(2))
            {
                await SearchAndCollectAsync(q, requiredSeason: null).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(series.Name))
            {
                foreach (var sn in extraSeasons)
                {
                    if (!seasonToId.ContainsKey(sn))
                    {
                        await SearchAndCollectAsync($"{series.Name.Trim()} Season {sn}", requiredSeason: sn).ConfigureAwait(false);
                    }
                }
            }

            foreach (var (seasonNum, id) in seasonToId.OrderBy(kv => kv.Key).Take(5))
            {
                var infoUrl = BuildConsumetInfoUrl(baseUrl, provider, id);
                using var infoResp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                    http, infoUrl, cancellationToken: ct, apiKey: proxyApiKey).ConfigureAwait(false);
                if (!infoResp.IsSuccessStatusCode)
                {
                    if (infoResp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (int)infoResp.StatusCode >= 500)
                    {
                        hadTransientError = true;
                        _logger.LogWarning("Consumet gap-fill info returned HTTP {Code} for {Id} ({Provider}).", (int)infoResp.StatusCode, id, provider);
                    }
                    continue;
                }

                var infoJson = await infoResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var info = JsonSerializer.Deserialize<ConsumetAnimeInfo>(infoJson);
                if (info?.Episodes is { Count: > 0 })
                {
                    results.Add((seasonNum, info));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            hadTransientError = true;
            _logger.LogDebug(ex, "AnimeKai gap-fill lookup failed for {Series}", series.Name);
        }

        // Never poison the 6h cache with auth/5xx/network failures.
        if (!hadTransientError || results.Count > 0)
        {
            InfoCache[cacheKey] = (DateTime.UtcNow, results);
        }

        return results;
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
