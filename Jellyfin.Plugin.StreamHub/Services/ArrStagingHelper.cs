using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Isolates SABnzbd-emulated *Arr download artifacts into dedicated per-job staging folders
/// so Sonarr/Radarr RemoveCompletedDownloads (DeleteItemData) can never delete live library directories.
/// </summary>
internal static class ArrStagingHelper
{
    public const string StagingDirName = ".streamhub-arr-staging";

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
        var safeJobId = SanitizeSegment(string.IsNullOrWhiteSpace(nzoId) ? $"job-{Guid.NewGuid():N}" : nzoId);
        var dir = Path.Combine(ResolveStagingBase(config), safeJobId);
        Directory.CreateDirectory(dir);
        return dir;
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
                    var sourceKey = SourceRegistry.Key(m.Id, m.Titles[0].Id);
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
        if (payload.IsMovie || payload.Episode <= 0)
        {
            selected = allStrms;
        }
        else
        {
            var marker = $"S{Math.Max(1, payload.Season):D2}E{payload.Episode:D2}";
            selected = allStrms
                .Where(f => Path.GetFileName(f).Contains(marker, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (selected.Count == 0)
            {
                return string.Empty;
            }
        }

        var jobDir = CreateJobStagingDir(config, nzoId);
        foreach (var src in selected)
        {
            var dest = Path.Combine(jobDir, Path.GetFileName(src));
            File.Copy(src, dest, overwrite: true);
        }

        return jobDir;
    }

    internal static string SanitizeSegment(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }
}
