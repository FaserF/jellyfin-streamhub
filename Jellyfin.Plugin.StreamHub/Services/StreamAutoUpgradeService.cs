using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Decision returned by <see cref="StreamAutoUpgradeService.EvaluateStrmOverMkvDecision"/>
/// when comparing a .strm candidate against an existing MKV/MP4 episode or movie.
/// </summary>
public enum StrmFirstDecision
{
    PreferStrm,
    KeepMkvUnprobed,
    KeepMkvBrokenStrm,
    KeepMkvLowerRes,
    KeepMkvMissingAudio,
}

/// <summary>
/// Summary of a centralized StreamHub auto-upgrade audit &amp; migration cycle.
/// </summary>
public sealed record StreamAutoUpgradeSummary(
    int SeriesScanned,
    int StaleStrmWithLocalMkv,
    int ConsumetToDirectEligible,
    int MigratedToDirect,
    int WatermarkedFlaggedSeries,
    int RetroactivelyTaggedStrms = 0,
    int SkippedCloudIoReads = 0,
    int StrmProbesExecuted = 0,
    int RedundantMkvCandidates = 0);

/// <summary>
/// Centralized coordinator for StreamHub's STRM-first upgrade hierarchy (low Google Drive I/O):
/// Working &gt;=1080p STRM (EN/DE) &gt; Local MKV (fallback if STRM broken / &lt;1080p / missing EN or DE)
/// &gt; Consumet &gt; Watermarked/JA fallback.
/// Never performs bulk FUSE content reads under /cloud_pool/ or /merged/.
/// </summary>
public sealed class StreamAutoUpgradeService(
    DirectStrmMigrationService migrationService,
    ILogger<StreamAutoUpgradeService> logger)
{
    /// <summary>
    /// Default hard cap on lightweight HTTP playability probes per audit cycle.
    /// </summary>
    public const int DefaultMaxStrmProbesPerCycle = 50;

    /// <summary>
    /// Default cache TTL for .strm playability probe results.
    /// </summary>
    public static readonly TimeSpan DefaultProbeCacheTtl = TimeSpan.FromHours(24);

    private static readonly Regex EpisodeKeyRegex = new(
        @"S(\d{1,2})E(\d{1,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// Returns true when a path resides on a Google Drive / FUSE / mergerfs mount where bulk file
    /// enumeration or content reads would incur unnecessary Drive API traffic.
    /// </summary>
    public static bool IsCloudOrMergedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/cloud_pool/", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith("/cloud_pool", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/merged/", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith("/merged", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pure, zero-I/O decision rule for STRM-first enforcement:
    /// prefers a working &gt;=1080p .strm when it preserves EN/DE audio availability relative to the MKV.
    /// Unprobed .strm entries (height &lt;= 0) conservatively keep the MKV until verified.
    /// </summary>
    public static StrmFirstDecision EvaluateStrmOverMkvDecision(
        bool strmReachable,
        int strmHeight,
        bool strmHasEn,
        bool strmHasDe,
        bool mkvHasEn,
        bool mkvHasDe)
    {
        if (!strmReachable)
        {
            return StrmFirstDecision.KeepMkvBrokenStrm;
        }

        if (strmHeight <= 0)
        {
            return StrmFirstDecision.KeepMkvUnprobed;
        }

        if (strmHeight < 1080)
        {
            return StrmFirstDecision.KeepMkvLowerRes;
        }

        if ((mkvHasEn && !strmHasEn) || (mkvHasDe && !strmHasDe))
        {
            return StrmFirstDecision.KeepMkvMissingAudio;
        }

        return StrmFirstDecision.PreferStrm;
    }

    public static bool IsConsumetStrmUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && (url.Contains("/Stream/consumet/", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/ConsumetHls/", StringComparison.OrdinalIgnoreCase)
            || url.Contains("consumet-proxy:", StringComparison.OrdinalIgnoreCase));

    public static bool IsDirectStrmUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && url.Contains("/StreamHub/DirectStream/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Counts episode .strm files that already have a matching real local video file (.mkv/.mp4) in the same season folder.
    /// Returns 0 immediately for cloud/merged FUSE paths to avoid Google Drive API scans.
    /// </summary>
    public static int CountStaleStrmsWithLocalVideo(string seriesDir)
    {
        if (string.IsNullOrWhiteSpace(seriesDir) || IsCloudOrMergedPath(seriesDir) || !Directory.Exists(seriesDir))
        {
            return 0;
        }

        var localEpisodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var strmEpisodes = new List<string>();

        foreach (var file in Directory.EnumerateFiles(seriesDir, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            var name = Path.GetFileName(file);
            if (name.Contains("trailer", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = EpisodeKeyRegex.Match(name);
            if (!match.Success)
            {
                continue;
            }

            var key = $"{int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture):D2}x{int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture):D3}";
            if (ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                localEpisodes.Add(key);
            }
            else if (ext.Equals(".strm", StringComparison.OrdinalIgnoreCase))
            {
                strmEpisodes.Add(key);
            }
        }

        return strmEpisodes.Count(localEpisodes.Contains);
    }

    public async Task<StreamAutoUpgradeSummary> RunCycleAsync(
        PluginConfiguration config,
        IReadOnlyList<string> tvRoots,
        CancellationToken cancellationToken)
    {
        var seriesScanned = 0;
        var staleStrms = 0;
        var consumetEligible = 0;
        var watermarkedFlagged = 0;
        var retroactivelyTagged = 0;
        var skippedCloudIoReads = 0;

        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            if (IsCloudOrMergedPath(root))
            {
                skippedCloudIoReads++;
                logger.LogInformation("StreamAutoUpgrade skipping cloud/merged FUSE root to minimize Google Drive I/O: {Root}", root);
                continue;
            }

            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsCloudOrMergedPath(dir))
                {
                    skippedCloudIoReads++;
                    continue;
                }

                seriesScanned++;
                staleStrms += CountStaleStrmsWithLocalVideo(dir);
                if (!config.HygieneDryRun && StrmNamingHelper.IsAllowedRetroactiveRenamePath(dir))
                {
                    retroactivelyTagged += StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(dir, dryRun: false);
                }

                var strms = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFileName(f).Contains("trailer", StringComparison.OrdinalIgnoreCase));
                var hasConsumet = false;
                var hasWatermarked = false;
                foreach (var strm in strms)
                {
                    try
                    {
                        var url = (await File.ReadAllTextAsync(strm, cancellationToken).ConfigureAwait(false)).Trim();
                        if (IsConsumetStrmUrl(url))
                        {
                            hasConsumet = true;
                        }

                        if (WatermarkPolicyHelper.IsWatermarkedHost(url, config))
                        {
                            hasWatermarked = true;
                        }
                    }
                    catch (IOException)
                    {
                        // Ignore transiently locked files during audit.
                    }
                }

                if (hasConsumet)
                {
                    consumetEligible++;
                }

                if (hasWatermarked)
                {
                    watermarkedFlagged++;
                }
            }
        }

        var migrated = 0;
        var canMigrateDirect = config.Streaming.EnableStreamingChannels
            || (config.EnableConsumet && config.ConsumetDynamicDirectEnabled);
        if (!config.HygieneDryRun && canMigrateDirect)
        {
            var result = await migrationService.MigrateConsumetToDirectAsync(config, dryRun: false, cancellationToken).ConfigureAwait(false);
            migrated = result.ConvertedFiles;
        }

        var summary = new StreamAutoUpgradeSummary(
            seriesScanned,
            staleStrms,
            consumetEligible,
            migrated,
            watermarkedFlagged,
            retroactivelyTagged,
            skippedCloudIoReads,
            StrmProbesExecuted: 0,
            RedundantMkvCandidates: staleStrms);

        logger.LogInformation(
            "StreamAutoUpgrade cycle completed (STRM-first, low-Drive): scanned={Scanned}, redundantMkvCandidates={Redundant}, consumetSeries={Consumet}, migratedToDirect={Migrated}, watermarkedSeries={Watermarked}, retroactivelyTaggedStrms={Tagged}, skippedCloudIoReads={SkippedCloud}",
            summary.SeriesScanned,
            summary.RedundantMkvCandidates,
            summary.ConsumetToDirectEligible,
            summary.MigratedToDirect,
            summary.WatermarkedFlaggedSeries,
            summary.RetroactivelyTaggedStrms,
            summary.SkippedCloudIoReads);

        return summary;
    }
}
