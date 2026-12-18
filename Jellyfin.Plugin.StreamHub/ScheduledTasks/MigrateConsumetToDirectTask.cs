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
        var report = await _migrationService.MigrateConsumetToDirectAsync(config, dryRun: false, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "MigrateConsumetToDirectTask completed: scanned={Scanned}, converted={Converted}, kept={Kept}",
            report.ScannedConsumetFiles,
            report.ConvertedFiles,
            report.KeptConsumetFiles);
        progress.Report(100);
    }
}
