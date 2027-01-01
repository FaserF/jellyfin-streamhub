using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public partial class AnimeRcloneMigrationService
{
    private async Task<TitleMigrationPlan> AnalyzeCandidateAsync(
        CandidateTitle candidate,
        string baseUrl,
        string provider,
        string targetRoot,
        CancellationToken cancellationToken)
    {
        var cleanTitle = Regex.Replace(candidate.Title, @"\s*\(\d{4}\)\s*(\[.*\])?$", string.Empty).Trim();
        var isMovie = candidate.MediaType == "Movie";
        var targetSubRoot = isMovie ? AnimeStorageLinker.ResolveMoviesStorageRoot(targetRoot) : AnimeStorageLinker.ResolveTvStorageRoot(targetRoot);
        var safeTitle = Sanitize(cleanTitle);
        var existingFolder = !isMovie ? AnimeSeasonMapper.MatchExistingFolderName(cleanTitle, new[] { targetSubRoot }) : null;
        var targetFolderName = !string.IsNullOrWhiteSpace(existingFolder) ? existingFolder : safeTitle;

        var plan = new TitleMigrationPlan
        {
            Key = $"{candidate.MediaType.ToLowerInvariant()}:{SeerrBridgeService.ToSlug(cleanTitle)}",
            Title = candidate.Title,
            MediaType = candidate.MediaType,
            TvdbId = candidate.TvdbId,
            TmdbId = candidate.TmdbId,
            SourceDir = candidate.CloudDir,
            TargetDir = Path.Combine(targetSubRoot, targetFolderName)
        };

        var slug = await SearchConsumetSlugAsync(baseUrl, provider, cleanTitle, cancellationToken).ConfigureAwait(false);
        plan.ConsumetSlug = slug;

        ConsumetAnimeInfo? info = null;
        var hasSub = false;
        var hasDub = false;
        if (!string.IsNullOrWhiteSpace(slug))
        {
            info = await FetchAnimeInfoAsync(baseUrl, provider, slug, cancellationToken).ConfigureAwait(false);
            if (info?.Episodes != null && info.Episodes.Count > 0)
            {
                hasSub = true;
                var watchMeta = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(
                    _httpClient,
                    ConsumetMetadataEnricher.BuildConsumetStrmUrl(info.Episodes[0].Id, baseUrl, provider, null),
                    baseUrl,
                    _logger,
                    cancellationToken).ConfigureAwait(false);
                hasDub = !string.IsNullOrWhiteSpace(watchMeta?.DubUrl);
            }
        }

        plan.AnimeKaiHasSub = hasSub;
        plan.AnimeKaiHasDub = hasDub;

        var localVideos = Directory.EnumerateFiles(candidate.CloudDir, "*.*", SearchOption.AllDirectories)
            .Where(f => VideoExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var epLookup = BuildEpisodeLookup(candidate.Item);
        var seasonCache = new Dictionary<int, ConsumetAnimeInfo?>();

        foreach (var videoPath in localVideos)
        {
            var fi = new FileInfo(videoPath);
            var (seasonNum, epNum) = ParseSeasonAndEpisode(videoPath, isMovie);
            epLookup.TryGetValue((seasonNum, epNum), out var jfStreams);
            var quality = AnimeQualityComparer.InspectQuality(videoPath, fi.Length, jfStreams);

            ConsumetEpisode? matchedEp = null;
            if (info?.Episodes != null)
            {
                if (isMovie)
                {
                    matchedEp = info.Episodes.FirstOrDefault();
                }
                else if (seasonNum <= 1)
                {
                    matchedEp = info.Episodes.FirstOrDefault(e => e.Number == epNum);
                }
                else
                {
                    if (!seasonCache.TryGetValue(seasonNum, out var seasonInfo))
                    {
                        var sSlug = await SearchConsumetSlugAsync(baseUrl, provider, $"{cleanTitle} Season {seasonNum}", cancellationToken).ConfigureAwait(false);
                        seasonInfo = !string.IsNullOrWhiteSpace(sSlug) ? await FetchAnimeInfoAsync(baseUrl, provider, sSlug, cancellationToken).ConfigureAwait(false) : null;
                        seasonCache[seasonNum] = seasonInfo;
                    }
                    matchedEp = seasonInfo?.Episodes?.FirstOrDefault(e => e.Number == epNum);
                }
            }

            var (decision, warning) = AnimeQualityComparer.CompareWithAnimeKai(quality, matchedEp != null, hasSub, hasDub);
            var targetStrm = isMovie
                ? Path.Combine(plan.TargetDir, $"{safeTitle}.strm")
                : Path.Combine(plan.TargetDir, $"Season {seasonNum:D2}", $"{safeTitle} - S{seasonNum:D2}E{epNum:D2}.strm");

            if (decision == MigrationDecision.Eligible)
            {
                plan.EligibleCount++;
                plan.ReclaimableBytes += fi.Length;
            }
            else if (decision == MigrationDecision.WarnBetterQuality)
            {
                plan.WarnedCount++;
                if (!string.IsNullOrWhiteSpace(warning) && !plan.Warnings.Contains(warning))
                {
                    plan.Warnings.Add(warning);
                }
            }
            else if (decision == MigrationDecision.NotFound)
            {
                plan.NotFoundCount++;
            }

            plan.Items.Add(new EpisodeMigrationItem
            {
                ItemKey = $"{plan.Key}:S{seasonNum:D2}E{epNum:D2}",
                SeasonNumber = seasonNum,
                EpisodeNumber = epNum,
                LocalPath = videoPath,
                SizeBytes = fi.Length,
                LocalQuality = quality,
                ConsumetEpisodeId = matchedEp?.Id,
                AnimeKaiHasSub = hasSub,
                AnimeKaiHasDub = hasDub,
                Decision = decision,
                WarningReason = warning,
                TargetStrmPath = targetStrm
            });
        }

        return plan;
    }

    private async Task<string?> SearchConsumetSlugAsync(string baseUrl, string provider, string query, CancellationToken cancellationToken)
    {
        var url = $"{baseUrl}anime/{provider}/search/{Uri.EscapeDataString(query)}";
        using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(_httpClient, url, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return null;

        var normQuery = NormalizeTitle(query);
        string? firstId = null;
        foreach (var item in results.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id)) continue;
            firstId ??= id;
            if (!string.IsNullOrWhiteSpace(title) && NormalizeTitle(title) == normQuery)
            {
                return id;
            }
        }

        return firstId;
    }

    private async Task<ConsumetAnimeInfo?> FetchAnimeInfoAsync(string baseUrl, string provider, string slug, CancellationToken cancellationToken)
    {
        var url = $"{baseUrl}anime/{provider}/info/{Uri.EscapeDataString(slug)}";
        using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(_httpClient, url, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<ConsumetAnimeInfo>(json);
    }

    private async Task<bool> VerifyStreamReachableAsync(string episodeId, string baseUrl, string provider, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"{baseUrl}anime/{provider}/watch/{Uri.EscapeDataString(episodeId)}?category=sub";
            using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(_httpClient, url, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Stream verification request failed for {EpisodeId}", episodeId);
            return false;
        }
    }

    private Dictionary<(int Season, int Episode), IReadOnlyList<MediaStream>> BuildEpisodeLookup(BaseItem item)
    {
        var map = new Dictionary<(int, int), IReadOnlyList<MediaStream>>();
        if (item is Movie movie)
        {
            map[(0, 1)] = movie.GetMediaStreams();
            return map;
        }

        if (item is Series series)
        {
            var eps = _libraryManager.GetItemList(new InternalItemsQuery
            {
                AncestorIds = new[] { series.Id },
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true
            });
            foreach (var ep in eps.OfType<Episode>())
            {
                var s = ep.ParentIndexNumber ?? 1;
                var e = ep.IndexNumber ?? 0;
                if (e > 0) map[(s, e)] = ep.GetMediaStreams();
            }
        }

        return map;
    }

    private static string? ResolveCloudPoolDir(string itemPath, string sourceRoot, bool isMovie)
    {
        if (itemPath.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
        {
            return isMovie && File.Exists(itemPath) ? Path.GetDirectoryName(itemPath) : itemPath;
        }

        var dirPath = isMovie && File.Exists(itemPath) ? Path.GetDirectoryName(itemPath) : itemPath;
        if (string.IsNullOrWhiteSpace(dirPath)) return null;
        var folderName = Path.GetFileName(dirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var candidate = Path.Combine(sourceRoot, isMovie ? "movies" : "tv", folderName);
        return Directory.Exists(candidate) ? candidate : null;
    }

    private static (int Season, int Episode) ParseSeasonAndEpisode(string path, bool isMovie)
    {
        if (isMovie) return (0, 1);
        var m = SeasonEpRegex.Match(Path.GetFileName(path));
        if (m.Success && int.TryParse(m.Groups["s"].Value, out var s) && int.TryParse(m.Groups["e"].Value, out var e))
        {
            return (s, e);
        }

        return (1, 1);
    }

    private static void DeleteSourceWithSidecars(string videoPath, string stopRoot)
    {
        var dir = Path.GetDirectoryName(videoPath);
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        File.Delete(videoPath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            foreach (var sidecar in new[] { $"{baseName}.nfo", $"{baseName}-thumb.jpg", $"{baseName}.srt", $"{baseName}.ass" })
            {
                var p = Path.Combine(dir, sidecar);
                if (File.Exists(p)) File.Delete(p);
            }
        }
    }

    private static void CopyArtworkAndNfoIfMissing(string sourceDir, string targetDir, bool isMovie)
    {
        Directory.CreateDirectory(targetDir);
        var files = new[] { isMovie ? "movie.nfo" : "tvshow.nfo", "poster.jpg", "folder.jpg", "backdrop.jpg", "fanart.jpg", "banner.jpg", "clearlogo.png" };
        foreach (var f in files)
        {
            var src = Path.Combine(sourceDir, f);
            var dst = Path.Combine(targetDir, f);
            if (File.Exists(src) && !File.Exists(dst))
            {
                File.Copy(src, dst, overwrite: false);
            }
        }
    }

    private static void CleanupEmptyDirectories(string rootDir)
    {
        if (!Directory.Exists(rootDir)) return;
        foreach (var sub in Directory.GetDirectories(rootDir))
        {
            if (!Directory.EnumerateFileSystemEntries(sub).Any())
            {
                Directory.Delete(sub);
            }
        }

        if (!Directory.EnumerateFiles(rootDir, "*.*", SearchOption.AllDirectories)
                .Any(f => VideoExtensions.Contains(Path.GetExtension(f))))
        {
            Directory.Delete(rootDir, recursive: true);
        }
    }

    private static void RecalculateSummary(MigrationReport report)
    {
        report.Summary.TotalAnimeTitles = report.Titles.Count;
        report.Summary.EligibleItems = report.Titles.Sum(t => t.EligibleCount);
        report.Summary.WarnedItems = report.Titles.Sum(t => t.WarnedCount);
        report.Summary.NotFoundItems = report.Titles.Sum(t => t.NotFoundCount);
        report.Summary.AlreadyMigratedItems = report.Titles.Sum(t => t.AlreadyMigratedCount);
        report.Summary.TotalReclaimableBytes = report.Titles.Sum(t => t.ReclaimableBytes);
    }

    private static TitleMigrationPlan CloneTitlePlan(TitleMigrationPlan src) => new()
    {
        Key = src.Key,
        Title = src.Title,
        MediaType = src.MediaType,
        TvdbId = src.TvdbId,
        TmdbId = src.TmdbId,
        SourceDir = src.SourceDir,
        TargetDir = src.TargetDir,
        ConsumetSlug = src.ConsumetSlug,
        AnimeKaiHasSub = src.AnimeKaiHasSub,
        AnimeKaiHasDub = src.AnimeKaiHasDub,
        ReclaimableBytes = src.ReclaimableBytes,
        EligibleCount = src.EligibleCount,
        WarnedCount = src.WarnedCount,
        NotFoundCount = src.NotFoundCount,
        AlreadyMigratedCount = src.AlreadyMigratedCount,
        Warnings = new List<string>(src.Warnings),
        Items = src.Items.Select(i => new EpisodeMigrationItem
        {
            ItemKey = i.ItemKey,
            SeasonNumber = i.SeasonNumber,
            EpisodeNumber = i.EpisodeNumber,
            LocalPath = i.LocalPath,
            SizeBytes = i.SizeBytes,
            LocalQuality = i.LocalQuality,
            ConsumetEpisodeId = i.ConsumetEpisodeId,
            AnimeKaiHasSub = i.AnimeKaiHasSub,
            AnimeKaiHasDub = i.AnimeKaiHasDub,
            Decision = i.Decision,
            WarningReason = i.WarningReason,
            TargetStrmPath = i.TargetStrmPath
        }).ToList()
    };

    private static string NormalizeTitle(string input) =>
        new string(input.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static string EnsureTrailingSlash(string? url) =>
        string.IsNullOrWhiteSpace(url) ? string.Empty : (url.EndsWith('/') ? url : url + "/");

    private static string Sanitize(string name) =>
        string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();

    private sealed record CandidateTitle(BaseItem Item, string Title, string MediaType, string CloudDir, string? TvdbId, string? TmdbId);
}
