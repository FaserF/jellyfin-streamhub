using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Services.Dexter;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Scheduled task for synchronizing Dexter subscriptions, Seerr requests, and featured recommendations.
/// </summary>
public sealed class DexterSyncTask(DexterSyncService syncService) : IScheduledTask
{
    public string Name => "StreamHub Dexter Library Sync";
    public string Key => "StreamHubDexterSync";
    public string Description => "Synchronizes Dexter (dexter.pw) subscriptions, Seerr requests, and featured recommendations into a dedicated library.";
    public string Category => "StreamHub";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(10);
        await syncService.SyncAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(14).Ticks
            }
        };
    }
}
