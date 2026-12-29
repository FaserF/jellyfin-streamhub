using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal sealed record SeasonBounds(int MaxEpisode, DateTime? LastAirDate);

/// <summary>
/// Quarantines provably out-of-bounds, phantom, or absolute-numbered duplicate [EmbyEpisode-*] STRM files
/// (e.g. Solo Leveling S01E25 duplicating S02E13, or phantom S02E14-S02E25) using TVMaze season bounds
/// and an offline cross-season duplicate heuristic. Never hard-deletes files.
/// </summary>
internal static partial class EmbyEpisodeBoundsGuard
{
    private static readonly HashSet<string> EpisodeMediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".webm", ".strm"
    };

    [GeneratedRegex(@"^Season\s+(?<num>\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonDirRx();

    [GeneratedRegex(@"\[(?:[^\]]*)\]", RegexOptions.Compiled)]
    private static partial Regex BracketTagRx();

    [GeneratedRegex(@"^(?:Episode|Folge|Ep\.?)\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericEpTitleRx();

    [GeneratedRegex(@"^(?:S\d{1,2}E\d{1,3}\s*[-–—:]\s*)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingEpCodeRx();

    internal static async Task<int> QuarantineOutOfBoundsEmbyEpisodesAsync(
        IEnumerable<string> tvRoots,
        string quarantineRoot,
        HttpClient httpClient,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var quarantined = 0;
        var boundsCache = new Dictionary<string, Dictionary<int, SeasonBounds>?>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            IEnumerable<string> showDirs;
            try
            {
                showDirs = Directory.EnumerateDirectories(root).ToList();
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "EmbyEpisodeBoundsGuard could not enumerate {Root}", root);
                continue;
            }

            foreach (var showDir in showDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ContainsEmbyEpisodeInRegularSeasons(showDir))
                {
                    continue;
                }

                var showName = Path.GetFileName(showDir);
                if (!boundsCache.TryGetValue(showName, out var bounds))
                {
                    bounds = await FetchSeasonBoundsAsync(showDir, httpClient, logger, cancellationToken).ConfigureAwait(false);
                    boundsCache[showName] = bounds;
                    await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                }

                var toQuarantine = FindOutOfBoundsEmbyEpisodeFiles(showDir, bounds, DateTime.UtcNow);
                foreach (var file in toQuarantine)
                {
                    if (MoveToQuarantine(file, showDir, quarantineRoot, logger))
                    {
                        quarantined++;
                    }
                }
            }
        }

        if (quarantined > 0)
        {
            logger.LogInformation("EmbyEpisodeBoundsGuard quarantined {Count} invalid/duplicate [EmbyEpisode-*] file(s) to {Root}.", quarantined, quarantineRoot);
        }

        return quarantined;
    }

    internal static List<string> FindOutOfBoundsEmbyEpisodeFiles(
        string showDir,
        IReadOnlyDictionary<int, SeasonBounds>? tvMazeBounds,
        DateTime utcNow)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(showDir))
        {
            return new List<string>();
        }

        var episodesBySeason = new Dictionary<int, List<(string Path, int Episode, bool IsEmby, string NormTitle, string RawTitle)>>();
        foreach (var sDir in Directory.EnumerateDirectories(showDir))
        {
            var sm = SeasonDirRx().Match(Path.GetFileName(sDir));
            if (!sm.Success || !int.TryParse(sm.Groups["num"].Value, out var season) || season <= 0)
            {
                continue;
            }

            var list = new List<(string Path, int Episode, bool IsEmby, string NormTitle, string RawTitle)>();
            foreach (var file in Directory.EnumerateFiles(sDir))
            {
                if (!EpisodeMediaExts.Contains(Path.GetExtension(file)))
                {
                    continue;
                }

                if (!EpisodeNumberRepairHelper.TryParseSeasonEpisode(file, out _, out var ep) || ep <= 0)
                {
                    continue;
                }

                var fileName = Path.GetFileName(file);
                var isEmby = fileName.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase);
                var rawTitle = ExtractEpisodeTitleFromFileName(file);
                if (isEmby && string.IsNullOrWhiteSpace(rawTitle))
                {
                    rawTitle = ExtractEpisodeTitle(file);
                }
                var normTitle = NormalizeTitle(rawTitle);
                list.Add((file, ep, isEmby, normTitle, rawTitle));
            }

            if (list.Count > 0)
            {
                episodesBySeason[season] = list.OrderBy(x => x.Episode).ToList();
            }
        }

        if (episodesBySeason.Count == 0)
        {
            return new List<string>();
        }

        // 1. Authoritative TVMaze season-bounds check
        if (tvMazeBounds != null && tvMazeBounds.Count > 0)
        {
            var maxAuthSeason = tvMazeBounds.Keys.Max();
            foreach (var (season, eps) in episodesBySeason)
            {
                if (!tvMazeBounds.TryGetValue(season, out var bounds) || bounds.MaxEpisode <= 0)
                {
                    continue;
                }

                var seasonEnded = bounds.LastAirDate.HasValue && bounds.LastAirDate.Value.Date < utcNow.Date.AddDays(-30);
                var isEarlierSeason = season < maxAuthSeason;
                var prevEp = 0;

                foreach (var (path, ep, isEmby, _, rawTitle) in eps)
                {
                    var gap = prevEp > 0 && ep - prevEp > 1;
                    prevEp = ep;
                    if (!isEmby || ep <= bounds.MaxEpisode)
                    {
                        continue;
                    }

                    var isGeneric = GenericEpTitleRx().IsMatch(rawTitle.Trim());
                    if (isEarlierSeason || (season == maxAuthSeason && (isGeneric || gap || seasonEnded)))
                    {
                        result.Add(path);
                    }
                }
            }
        }

        // 2. Offline absolute-numbered duplicate check (e.g. S01E25 matching S02E13 title after gap > 1)
        var maxLocalSeason = episodesBySeason.Keys.Max();
        foreach (var (season, eps) in episodesBySeason.Where(kv => kv.Key < maxLocalSeason))
        {
            var laterTitles = new HashSet<string>(
                episodesBySeason
                    .Where(kv => kv.Key > season)
                    .SelectMany(kv => kv.Value)
                    .Select(x => x.NormTitle)
                    .Where(t => t.Length >= 5 && !GenericEpTitleRx().IsMatch(t)),
                StringComparer.Ordinal);

            var prevEp = 0;
            foreach (var (path, ep, isEmby, normTitle, rawTitle) in eps)
            {
                var gap = prevEp > 0 && ep - prevEp > 1;
                prevEp = ep;
                if (isEmby && gap && normTitle.Length >= 5 && !GenericEpTitleRx().IsMatch(rawTitle.Trim()) && laterTitles.Contains(normTitle))
                {
                    result.Add(path);
                }
            }
        }

        return result.ToList();
    }

    private static bool ContainsEmbyEpisodeInRegularSeasons(string showDir)
    {
        try
        {
            foreach (var sDir in Directory.EnumerateDirectories(showDir))
            {
                var sm = SeasonDirRx().Match(Path.GetFileName(sDir));
                if (!sm.Success || !int.TryParse(sm.Groups["num"].Value, out var season) || season <= 0)
                {
                    continue;
                }

                if (Directory.EnumerateFiles(sDir, "*[EmbyEpisode-*.strm").Any())
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }

        return false;
    }

    private static string ExtractEpisodeTitleFromFileName(string filePath)
    {
        var stem = Path.GetFileNameWithoutExtension(filePath);
        stem = BracketTagRx().Replace(stem, " ").Trim();
        var m = Regex.Match(stem, @"S\d{1,2}E\d{1,3}\s*[-–—_.]*\s*(?<title>.+)$", RegexOptions.IgnoreCase);
        var raw = m.Success ? m.Groups["title"].Value.Trim(' ', '-', '_', '.') : string.Empty;
        return LeadingEpCodeRx().Replace(raw, string.Empty).Trim();
    }

    private static string ExtractEpisodeTitle(string filePath)
    {
        var nfoPath = Path.ChangeExtension(filePath, ".nfo");
        if (File.Exists(nfoPath))
        {
            try
            {
                var title = XDocument.Load(nfoPath).Root?.Element("title")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(title))
                {
                    return LeadingEpCodeRx().Replace(title, string.Empty).Trim();
                }
            }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
            {
                // Fall back to filename parsing
            }
        }

        return ExtractEpisodeTitleFromFileName(filePath);
    }

    private static string NormalizeTitle(string title) =>
        new(title.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool MoveToQuarantine(string filePath, string showDir, string quarantineRoot, ILogger logger)
    {
        try
        {
            var seasonName = Path.GetFileName(Path.GetDirectoryName(filePath) ?? "Season");
            var showName = Path.GetFileName(showDir);
            var targetDir = Path.Combine(quarantineRoot, showName, seasonName);
            Directory.CreateDirectory(targetDir);

            var destPath = Path.Combine(targetDir, Path.GetFileName(filePath));
            File.Move(filePath, destPath, overwrite: true);

            var nfo = Path.ChangeExtension(filePath, ".nfo");
            if (File.Exists(nfo))
            {
                File.Move(nfo, Path.Combine(targetDir, Path.GetFileName(nfo)), overwrite: true);
            }

            var thumb = Path.ChangeExtension(filePath, null) + "-thumb.jpg";
            if (File.Exists(thumb))
            {
                File.Move(thumb, Path.Combine(targetDir, Path.GetFileName(thumb)), overwrite: true);
            }

            logger.LogInformation("Quarantined invalid [EmbyEpisode-*] file {Src} -> {Dst}", filePath, destPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not quarantine {File}", filePath);
            return false;
        }
    }

    private static async Task<Dictionary<int, SeasonBounds>?> FetchSeasonBoundsAsync(
        string showDir,
        HttpClient httpClient,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));

            var hints = ConsumetEpisodeFallbackEnricher.ReadExistingNfoHints(Path.Combine(showDir, "tvshow.nfo"));
            var (cleanTitle, _) = ConsumetEpisodeFallbackEnricher.SplitYearFromTitle(hints?.Title ?? Path.GetFileName(showDir));

            string? tvMazeId = hints?.TvMazeId;
            if (string.IsNullOrWhiteSpace(tvMazeId) && !string.IsNullOrWhiteSpace(hints?.TvdbId))
            {
                tvMazeId = await LookupShowIdAsync(httpClient, $"https://api.tvmaze.com/lookup/shows?thetvdb={Uri.EscapeDataString(hints.TvdbId)}", cts.Token).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(tvMazeId) && !string.IsNullOrWhiteSpace(hints?.ImdbId))
            {
                tvMazeId = await LookupShowIdAsync(httpClient, $"https://api.tvmaze.com/lookup/shows?imdb={Uri.EscapeDataString(hints.ImdbId)}", cts.Token).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(tvMazeId) && !string.IsNullOrWhiteSpace(cleanTitle))
            {
                tvMazeId = await LookupShowIdAsync(httpClient, $"https://api.tvmaze.com/singlesearch/shows?q={Uri.EscapeDataString(cleanTitle)}", cts.Token).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(tvMazeId))
            {
                return null;
            }

            using var resp = await httpClient.GetAsync($"https://api.tvmaze.com/shows/{Uri.EscapeDataString(tvMazeId)}/episodes", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var bounds = new Dictionary<int, (int MaxEp, DateTime? LastAir)>();
            foreach (var epEl in doc.RootElement.EnumerateArray())
            {
                if (!epEl.TryGetProperty("season", out var sEl) || !sEl.TryGetInt32(out var s) || s <= 0)
                {
                    continue;
                }

                if (!epEl.TryGetProperty("number", out var nEl) || !nEl.TryGetInt32(out var e) || e <= 0)
                {
                    continue;
                }

                DateTime? airDate = null;
                if (epEl.TryGetProperty("airdate", out var aEl) && aEl.ValueKind == JsonValueKind.String &&
                    DateTime.TryParseExact(aEl.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedAir))
                {
                    airDate = parsedAir;
                }

                if (!bounds.TryGetValue(s, out var cur))
                {
                    bounds[s] = (e, airDate);
                }
                else
                {
                    var maxEp = Math.Max(cur.MaxEp, e);
                    var maxAir = cur.LastAir.HasValue && airDate.HasValue
                        ? (airDate > cur.LastAir ? airDate : cur.LastAir)
                        : (airDate ?? cur.LastAir);
                    bounds[s] = (maxEp, maxAir);
                }
            }

            return bounds.ToDictionary(kv => kv.Key, kv => new SeasonBounds(kv.Value.MaxEp, kv.Value.LastAir));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "TVMaze bounds lookup failed for {ShowDir}", showDir);
            return null;
        }
    }

    private static async Task<string?> LookupShowIdAsync(HttpClient httpClient, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id) && id > 0
                ? id.ToString(CultureInfo.InvariantCulture)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
