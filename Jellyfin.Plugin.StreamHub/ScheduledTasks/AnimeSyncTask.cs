using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Scheduled task to synchronize anime fan-edits (Re:Zero, One Pace, Naruto Kai, Bleach Kai, Consumet).
/// </summary>
public class AnimeSyncTask : IScheduledTask
{
    private readonly IAnimeSyncService _syncService;
    private readonly ILogger<AnimeSyncTask> _logger;
    private readonly AiRecommendationService? _recommendationService;
    private readonly StreamRequestService? _requestService;
    private readonly DirectStrmMigrationService? _migrationService;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeSyncTask"/> class.
    /// </summary>
    public AnimeSyncTask(
        IAnimeSyncService syncService,
        ILogger<AnimeSyncTask> logger,
        AiRecommendationService? recommendationService = null,
        StreamRequestService? requestService = null,
        DirectStrmMigrationService? migrationService = null)
    {
        _syncService = syncService;
        _logger = logger;
        _recommendationService = recommendationService;
        _requestService = requestService;
        _migrationService = migrationService;
    }

    /// <inheritdoc />
    public string Name => "StreamHub Sync (.strm, downloads & .nfo)";

    /// <inheritdoc />
    public string Key => "AnimeKaiFanEditsSyncTask";

    /// <inheritdoc />
    public string Description => "Polls all enabled StreamHub providers (AnimeKai, Live-Action Movies/TV, and Mediathek), provisioning streams, downloads, and NFO metadata in Jellyfin.";

    /// <inheritdoc />
    public string Category => "StreamHub";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting scheduled StreamHub synchronization...");
        try
        {
            var result = await _syncService.SyncAllAsync(null, cancellationToken, progress).ConfigureAwait(false);
            _logger.LogInformation("StreamHub sync completed: {Count} items synced across active providers.", result.TotalEpisodesSynced);

            var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            var localTvRoots = new[] { "/data/merged/tv", "/data/tv" };
            var strmRoots = new[]
            {
                !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? System.IO.Path.Combine(config.DedicatedStoragePath.Trim(), "tv") : "/data/animekai/tv",
                !string.IsNullOrWhiteSpace(config.TvStoragePath) ? config.TvStoragePath.Trim() : "/data/streams/tv",
                "/data/streams/dexter/tv"
            };
            PruneDynamicAnimeStrmTask.PruneStrmsCoveredByLocalVideos(strmRoots, localTvRoots, _logger);
            PruneDynamicAnimeStrmTask.PruneStrmsCoveredByLocalVideos(
                new[]
                {
                    !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? System.IO.Path.Combine(config.DedicatedStoragePath.Trim(), "movies") : "/data/animekai/movies",
                    !string.IsNullOrWhiteSpace(config.MoviesStoragePath) ? config.MoviesStoragePath.Trim() : "/data/streams/movies",
                    "/data/streams/dexter/movies"
                },
                new[] { "/data/merged/movies", "/data/movies" },
                _logger);
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.CollapseMediathekStreamDuplicates(localTvRoots, _logger);
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localTvRoots, _logger);

            if (_requestService != null)
            {
                await _requestService.SyncPendingRequestsAndRescueSeerrAsync(cancellationToken).ConfigureAwait(false);
            }

            if (_recommendationService != null && config.EnableAutoRecommendProvisioning)
            {
                await _recommendationService.RunAutoProvisionAsync(config, cancellationToken).ConfigureAwait(false);
            }

            if (_migrationService != null && config.Streaming.EnableStreamingChannels)
            {
                try
                {
                    var migration = await _migrationService.MigrateConsumetToDirectAsync(config, config.HygieneDryRun, cancellationToken).ConfigureAwait(false);
                    _logger.LogInformation(
                        "Automatic Consumet-to-DirectStream migration after sync: scanned={Scanned}, converted={Converted}, kept={Kept}",
                        migration.ScannedConsumetFiles,
                        migration.ConvertedFiles,
                        migration.KeptConsumetFiles);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Automatic Consumet-to-DirectStream migration after sync failed; Consumet playback fallback remains active.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Anime Kai sync task was canceled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error occurred during Anime Kai sync task.");
            throw;
        }
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        var intervalHours = Plugin.Instance?.Configuration.SyncIntervalHours ?? 12;
        if (intervalHours < 1)
        {
            intervalHours = 12;
        }

        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(intervalHours).Ticks
            }
        };
    }
}
