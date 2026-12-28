using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Daily scheduled task executing StreamHub's centralized auto-upgrade &amp; audit cycle.
/// </summary>
public sealed class StreamAutoUpgradeTask(StreamAutoUpgradeService upgradeService) : IScheduledTask
{
    public string Name => "StreamHub Auto-Upgrade & Audit";

    public string Key => "StreamAutoUpgradeTask";

    public string Description => "Enforces STRM-first policy with low Google Drive I/O (skips /cloud_pool/ and /merged/ bulk reads), audits local .strm/MKV overlap, and migrates eligible Consumet streams to native DirectStream.";

    public string Category => "StreamHub";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(4).Add(TimeSpan.FromMinutes(5)).Ticks
        }
    ];

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(10);
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var tvRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config)
            .Where(r => !StreamAutoUpgradeService.IsCloudOrMergedPath(r))
            .ToArray();
        await upgradeService.RunCycleAsync(config, tvRoots, cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }
}
