using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Isolates SABnzbd-emulated *Arr download artifacts into dedicated per-job staging folders
/// so Sonarr/Radarr RemoveCompletedDownloads (DeleteItemData) can never delete live library directories.
/// </summary>
internal static class ArrStagingHelper
{
    public const string StagingDirName = ".streamhub-arr-staging";
    private static long _lastPruneUtcTicks;

    public static string ResolveStagingBase(PluginConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.ArrDownloadPath))
        {
            return Path.Combine(config.ArrDownloadPath.Trim(), StagingDirName);
        }

        if (!string.IsNullOrWhiteSpace(config.DedicatedStoragePath))
        {
            return Path.Combine(config.DedicatedStoragePath.Trim(), StagingDirName);
        }

        if (Directory.Exists("/data/downloads"))
        {
            return Path.Combine("/data/downloads/animekai", StagingDirName);
        }

        return Path.Combine("/data/animekai", StagingDirName);
    }

    public static string CreateJobStagingDir(PluginConfiguration config, string nzoId)
    {
        var stagingBase = ResolveStagingBase(config);
        MaybePruneOldStagingDirs(stagingBase);
        var safeJobId = SanitizeSegment(string.IsNullOrWhiteSpace(nzoId) ? $"job-{Guid.NewGuid():N}" : nzoId);
        var dir = Path.Combine(stagingBase, safeJobId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void MaybePruneOldStagingDirs(string stagingBase)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        var prevTicks = Interlocked.Read(ref _lastPruneUtcTicks);
        if (prevTicks != 0 && TimeSpan.FromTicks(nowTicks - prevTicks) < TimeSpan.FromHours(6))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPruneUtcTicks, nowTicks, prevTicks) != prevTicks)
        {
            return;
        }

        PruneOldStagingDirs(stagingBase, TimeSpan.FromHours(48));
    }

    internal static int PruneOldStagingDirs(string stagingBase, TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(stagingBase) || !IsSafeStagingPath(Path.Combine(stagingBase, "check")) || !Directory.Exists(stagingBase))
        {
            return 0;
        }

        var cutoffUtc = DateTime.UtcNow - maxAge;
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(stagingBase))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) < cutoffUtc && IsSafeStagingPath(dir))
                {
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
            }
            catch (IOException)
            {
                // Ignore directories currently being imported by Sonarr/Radarr.
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore unremovable entries.
            }
        }

        return removed;
    }

    public static bool IsSafeStagingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var segments = path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => string.Equals(s, "..", StringComparison.Ordinal)))
        {
            return false;
        }

        return segments.Any(s => string.Equals(s, StagingDirName, StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<string> StageStrmFileAsync(
        PluginConfiguration config,
        string nzoId,
        string fileName,
        string streamUrl,
        CancellationToken cancellationToken)
    {
        var jobDir = CreateJobStagingDir(config, nzoId);
        var safeFile = SanitizeSegment(fileName.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) ? fileName : $"{fileName}.strm");
        await File.WriteAllTextAsync(Path.Combine(jobDir, safeFile), streamUrl, cancellationToken).ConfigureAwait(false);
        return jobDir;
    }

    public static async Task<(string JobDir, int EpisodesWritten)> StageDirectAnimeAsync(
        PluginConfiguration config,
        string nzoId,
        int aniListId,
        string fallbackTitle,
        int season,
        int? specificEpisode,
        AniListCatalog aniList,
        SourceRegistry sourceRegistry,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var anime = await aniList.GetAsync(aniListId, cancellationToken).ConfigureAwait(false);
        var title = string.IsNullOrWhiteSpace(anime.Title) ? fallbackTitle : anime.Title;
        var excludedTokens = Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        if (Providers.Consumet.ConsumetLibraryHygieneHelper.IsExcludedMatch(
            excludedTokens,
            title,
            fallbackTitle,
            aniListId.ToString(CultureInfo.InvariantCulture)))
        {
            logger.LogInformation("Skipping excluded DirectAnime staging for {Title} (AniList {AniListId}).", LogSanitizer.Sanitize(title), aniListId);
            return (string.Empty, 0);
        }

        var episodeNumbers = new List<decimal>();
        if (specificEpisode is > 0)
        {
            episodeNumbers.Add(specificEpisode.Value);
        }
        else
        {
            var matches = await sourceRegistry.SearchAsync(anime, cancellationToken).ConfigureAwait(false);
            foreach (var m in matches)
            {
                if (m.Titles.Count == 0)
                {
                    continue;
                }

                try
                {
                    var exactTitle = m.Titles.FirstOrDefault(t => SourceRegistry.IsExact(t, anime)) ?? m.Titles[0];
                    var sourceKey = SourceRegistry.Key(m.Id, exactTitle.Id);
                    var eps = await sourceRegistry.EpisodesAsync(sourceKey, anime, cancellationToken).ConfigureAwait(false);
                    if (eps.Count > 0)
                    {
                        episodeNumbers.AddRange(eps.Select(e => e.Number).Distinct().OrderBy(n => n));
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Episode listing failed for {Site} during staging", m.Id);
                }
            }

            if (episodeNumbers.Count == 0 && anime.AvailableEpisodes is > 0)
            {
                for (var i = 1; i <= anime.AvailableEpisodes.Value; i++)
                {
                    episodeNumbers.Add(i);
                }
            }
        }

        if (episodeNumbers.Count == 0)
        {
            return (string.Empty, 0);
        }

        var safeTitle = SanitizeSegment(title);
        var sNum = Math.Max(1, season);
        var jobDir = CreateJobStagingDir(config, nzoId);
        var written = 0;
        foreach (var epNum in episodeNumbers)
        {
            var epLabel = epNum % 1 == 0
                ? $"E{((int)epNum):D2}"
                : $"E{epNum.ToString("00.#", CultureInfo.InvariantCulture)}";
            var strmPath = Path.Combine(jobDir, $"{safeTitle} - S{sNum:D2}{epLabel}.strm");
            var streamUrl = DirectArrHelper.BuildSignedDirectAnimeUrl(config, aniListId, epNum);
            await File.WriteAllTextAsync(strmPath, streamUrl, cancellationToken).ConfigureAwait(false);
            written++;
        }

        return (jobDir, written);
    }

    public static string StageConsumetStrmFromDirectory(
        PluginConfiguration config,
        string nzoId,
        string showDir,
        NzbPayloadToken payload)
    {
        if (string.IsNullOrWhiteSpace(showDir) || !Directory.Exists(showDir))
        {
            return string.Empty;
        }

        var allStrms = Directory.EnumerateFiles(showDir, "*.strm", SearchOption.AllDirectories).ToList();
        if (allStrms.Count == 0)
        {
            return string.Empty;
        }

        List<string> selected;
        var renameSeasonFrom = 0;
        if (payload.IsMovie || payload.Episode <= 0)
        {
            selected = allStrms;
        }
        else
        {
            var targetSeason = Math.Max(1, payload.Season);
            var marker = $"S{targetSeason:D2}E{payload.Episode:D2}";
            selected = allStrms
                .Where(f => Path.GetFileName(f).Contains(marker, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (selected.Count == 0 && targetSeason > 1)
            {
                var dirName = Path.GetFileName(showDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var seasonInDir = DirectArrHelper.TryExtractExplicitSeason(dirName);
                if (seasonInDir == targetSeason)
                {
                    var relMarker = $"S01E{payload.Episode:D2}";
                    selected = allStrms
                        .Where(f => Path.GetFileName(f).Contains(relMarker, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (selected.Count > 0)
                    {
                        renameSeasonFrom = 1;
                    }
                }
            }

            if (selected.Count == 0)
            {
                return string.Empty;
            }
        }

        var jobDir = CreateJobStagingDir(config, nzoId);
        foreach (var src in selected)
        {
            var destName = Path.GetFileName(src);
            if (renameSeasonFrom == 1 && payload.Season > 1 && payload.Episode > 0)
            {
                var relMarker = $"S01E{payload.Episode:D2}";
                var targetMarker = $"S{payload.Season:D2}E{payload.Episode:D2}";
                destName = destName.Replace(relMarker, targetMarker, StringComparison.OrdinalIgnoreCase);
            }

            var dest = Path.Combine(jobDir, destName);
            File.Copy(src, dest, overwrite: true);
        }

        return jobDir;
    }

    public static async Task<string> StageConsumetEpisodeDirectAsync(
        PluginConfiguration config,
        string nzoId,
        NzbPayloadToken payload,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(payload.EpisodeId))
        {
            return string.Empty;
        }

        var provider = string.IsNullOrWhiteSpace(payload.Provider)
            ? (string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant())
            : payload.Provider.Trim().ToLowerInvariant();
        var baseUrl = string.IsNullOrWhiteSpace(config.ConsumetApiUrl)
            ? "http://consumet-proxy:3000"
            : config.ConsumetApiUrl.Trim();
        var streamUrl = ConsumetMetadataEnricher.BuildConsumetStrmUrl(payload.EpisodeId, baseUrl, provider, config.PublicServerUrl);
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            return string.Empty;
        }

        var safeTitle = SanitizeSegment(string.IsNullOrWhiteSpace(payload.ShowTitle) ? payload.ShowSlug : payload.ShowTitle);
        var fileName = payload.IsMovie
            ? $"{safeTitle}.strm"
            : $"{safeTitle} - S{Math.Max(1, payload.Season):D2}E{Math.Max(1, payload.Episode):D2}.strm";
        return await StageStrmFileAsync(config, nzoId, fileName, streamUrl, cancellationToken).ConfigureAwait(false);
    }

    internal static string ResolveShowDirectory(string root, string showTitle, string? showSlug, bool isMovie = false)
    {
        var direct = Path.Combine(root, SanitizeSegment(showTitle));
        if (Directory.Exists(direct))
        {
            return direct;
        }

        static string Normalize(string value, bool stripNumericSlugSuffix = false)
        {
            var s = value.Trim();
            if (stripNumericSlugSuffix)
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"-\d+$", string.Empty);
            }

            s = s.Replace('-', ' ').Replace('_', ' ');
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*\(\d{4}\)\s*$", string.Empty);
            string prev;
            do
            {
                prev = s;
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"[\s\-_]*(?:\bSeason\s*\d+\b|\b\d+(?:st|nd|rd|th)\s+Season\b|\bS\d{1,2}\b|\bPart\s*\d+\b|\bUncensored\b|\bCensored\b|\bDub\b|\bSub\b)\s*$",
                    string.Empty,
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            }
            while (!string.Equals(s, prev, StringComparison.Ordinal));
            return new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        }

        var targetTitle = Normalize(showTitle);
        var targetSlug = string.IsNullOrWhiteSpace(showSlug) ? string.Empty : Normalize(showSlug, stripNumericSlugSuffix: true);

        var candidateRoots = isMovie
            ? new[] { root, "/data/movies", "/data/animekai/movies", "/data/local/movies" }
            : new[] { root, "/data/tv", "/data/animekai/tv", "/data/local/tv" };

        foreach (var candidateRoot in candidateRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(candidateRoot))
            {
                continue;
            }

            foreach (var dir in Directory.EnumerateDirectories(candidateRoot))
            {
                var normDir = Normalize(Path.GetFileName(dir));
                if ((!string.IsNullOrEmpty(targetTitle) && normDir == targetTitle) ||
                    (!string.IsNullOrEmpty(targetSlug) && normDir == targetSlug))
                {
                    return dir;
                }
            }
        }

        return direct;
    }

    internal static string SanitizeSegment(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }
}
