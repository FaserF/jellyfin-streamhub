using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Summary of a centralized StreamHub auto-upgrade audit &amp; migration cycle.
/// </summary>
public sealed record StreamAutoUpgradeSummary(
    int SeriesScanned,
    int StaleStrmWithLocalMkv,
    int ConsumetToDirectEligible,
    int MigratedToDirect,
    int WatermarkedFlaggedSeries,
    int RetroactivelyTaggedStrms = 0);

/// <summary>
/// Centralized coordinator for StreamHub's upgrade hierarchy:
/// Local MKV (Dual-Audio / EN) &gt; Clean DirectStream &gt; Consumet &gt; Watermarked/JA fallback.
/// </summary>
public sealed class StreamAutoUpgradeService(
    DirectStrmMigrationService migrationService,
    ILogger<StreamAutoUpgradeService> logger)
{
    private static readonly Regex EpisodeKeyRegex = new(
        @"S(\d{1,2})E(\d{1,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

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
    /// </summary>
    public static int CountStaleStrmsWithLocalVideo(string seriesDir)
    {
        if (string.IsNullOrWhiteSpace(seriesDir) || !Directory.Exists(seriesDir))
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

        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)))
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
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
            retroactivelyTagged);

        logger.LogInformation(
            "StreamAutoUpgrade cycle completed: scanned={Scanned}, staleStrmsWithLocal={Stale}, consumetSeries={Consumet}, migratedToDirect={Migrated}, watermarkedSeries={Watermarked}, retroactivelyTaggedStrms={Tagged}",
            summary.SeriesScanned,
            summary.StaleStrmWithLocalMkv,
            summary.ConsumetToDirectEligible,
            summary.MigratedToDirect,
            summary.WatermarkedFlaggedSeries,
            summary.RetroactivelyTaggedStrms);

        return summary;
    }
}
