using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Background scheduled task that migrates eligible Consumet .strm files across
/// /data/animekai and /data/tv to native zero-proxy DirectStream URLs.
/// </summary>
public sealed class MigrateConsumetToDirectTask : IScheduledTask
{
    private readonly DirectStrmMigrationService _migrationService;
    private readonly ILogger<MigrateConsumetToDirectTask> _logger;

    public MigrateConsumetToDirectTask(
        DirectStrmMigrationService migrationService,
        ILogger<MigrateConsumetToDirectTask> logger)
    {
        _migrationService = migrationService;
        _logger = logger;
    }

    public string Name => "Migrate Consumet .strm to Native DirectStream";

    public string Key => "MigrateConsumetToDirectTask";

    public string Description => "Converts eligible Consumet .strm files across /data/animekai and /data/tv to native zero-proxy DirectStream pointers.";

    public string Category => "StreamHub";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(5);
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var tvRoots = CanonicalTvRootHelper.GetAllTvRoots(config);
        var excludedTokens = (config.ConsumetExcludedShows ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var prunedExcluded = Providers.Consumet.ConsumetLibraryHygieneHelper.PruneExcludedFolders(tvRoots, excludedTokens, _logger);
        progress.Report(15);

        var relocatedSequels = Providers.Consumet.ConsumetLibraryHygieneHelper.RelocateMisfiledSequelEpisodes(tvRoots, _logger);
        progress.Report(25);

        var (mergedFiles, removedCrossDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(tvRoots, _logger);
        progress.Report(40);

        var brokenNfosRemoved = Providers.Consumet.ConsumetLibraryHygieneHelper.RepairOrRemoveBrokenEpisodeNfos(tvRoots, _logger);
        progress.Report(55);

        var report = await _migrationService.MigrateConsumetToDirectAsync(config, dryRun: false, cancellationToken).ConfigureAwait(false);
        progress.Report(80);

        var audit = await _migrationService.AuditAndRepairDirectStrmsAsync(config, dryRun: false, cancellationToken).ConfigureAwait(false);
        var collapsedDups = Providers.Consumet.ConsumetLibraryHygieneHelper.DeduplicateSeasonAndMovieStrms(
            tvRoots,
            Array.Empty<string>(),
            config.EnableMultiVersionFiles,
            _logger);

        _logger.LogInformation(
            "MigrateConsumetToDirectTask completed: prunedExcluded={Pruned}, relocatedSequels={Relocated}, consolidatedMerged={Merged}, consolidatedDups={CDups}, consolidatedDirs={CDirs}, brokenNfosRemoved={Nfos}, scanned={Scanned}, converted={Converted}, kept={Kept}, auditRepaired={AuditRepaired}, collapsedDups={Collapsed}",
            prunedExcluded,
            relocatedSequels,
            mergedFiles,
            removedCrossDups,
            removedDirs,
            brokenNfosRemoved,
            report.ScannedConsumetFiles,
            report.ConvertedFiles,
            report.KeptConsumetFiles,
            audit.ConvertedFiles,
            collapsedDups);
        progress.Report(100);
    }
}
