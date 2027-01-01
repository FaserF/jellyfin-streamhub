using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Providers;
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
    private readonly MediaBrowser.Controller.Library.ILibraryManager? _libraryManager;
    private readonly IProviderManager? _providerManager;
    private readonly IDirectoryService? _directoryService;
    private readonly IHttpClientFactory? _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeSyncTask"/> class.
    /// </summary>
    public AnimeSyncTask(
        IAnimeSyncService syncService,
        ILogger<AnimeSyncTask> logger,
        AiRecommendationService? recommendationService = null,
        StreamRequestService? requestService = null,
        DirectStrmMigrationService? migrationService = null,
        MediaBrowser.Controller.Library.ILibraryManager? libraryManager = null,
        IProviderManager? providerManager = null,
        IDirectoryService? directoryService = null,
        IHttpClientFactory? httpClientFactory = null)
    {
        _syncService = syncService;
        _logger = logger;
        _recommendationService = recommendationService;
        _requestService = requestService;
        _migrationService = migrationService;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _directoryService = directoryService;
        _httpClientFactory = httpClientFactory;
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
            var localTvRoots = CanonicalTvRootHelper.DeduplicateCanonicalPaths(new[] { "/data/merged/tv", "/data/tv" });
            var strmRoots = CanonicalTvRootHelper.DeduplicateCanonicalPaths(new[]
            {
                !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? System.IO.Path.Combine(config.DedicatedStoragePath.Trim(), "tv") : "/data/animekai/tv",
                !string.IsNullOrWhiteSpace(config.TvStoragePath) ? config.TvStoragePath.Trim() : "/data/streams/tv",
                "/data/streams/dexter/tv"
            });
            var movieStrmRoots = CanonicalTvRootHelper.DeduplicateCanonicalPaths(new[]
            {
                !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? System.IO.Path.Combine(config.DedicatedStoragePath.Trim(), "movies") : "/data/animekai/movies",
                !string.IsNullOrWhiteSpace(config.MoviesStoragePath) ? config.MoviesStoragePath.Trim() : "/data/streams/movies",
                "/data/streams/dexter/movies"
            });
            var localMovieRoots = CanonicalTvRootHelper.DeduplicateCanonicalPaths(new[] { "/data/merged/movies", "/data/movies" });
            PruneDynamicAnimeStrmTask.PruneStrmsCoveredByLocalVideos(strmRoots, localTvRoots, _logger);
            PruneDynamicAnimeStrmTask.PruneStrmsCoveredByLocalVideos(
                movieStrmRoots,
                localMovieRoots,
                _logger);
            LocalDuplicateQuarantineHelper.Run(
                localTvRoots,
                localMovieRoots,
                "/data/.quarantine/duplicates",
                _logger);
            PruneDynamicAnimeStrmTask.RewriteHairpinLoopbackStrms(
                localTvRoots.Concat(strmRoots),
                config.PublicServerUrl,
                _logger);
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.PruneExcludedShows(
                localTvRoots.Concat(strmRoots).Concat(movieStrmRoots).Concat(localMovieRoots),
                config.ConsumetExcludedShows,
                _logger);
            var localHygieneTvRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config);
            if (!config.HygieneDryRun && localHygieneTvRoots.Count > 0)
            {
                var (mergedFiles, removedCrossDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(
                    localHygieneTvRoots,
                    _logger);
                if (mergedFiles > 0 || removedCrossDups > 0 || removedDirs > 0)
                {
                    _logger.LogInformation(
                        "Post-sync series consolidation: merged={Merged}, removedDups={Dups}, removedDirs={Dirs}.",
                        mergedFiles,
                        removedCrossDups,
                        removedDirs);
                }
            }
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.CollapseMediathekStreamDuplicates(localTvRoots, _logger);
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localTvRoots, _logger);
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.RepairStubEpisodeNfos(localTvRoots, _logger);
            Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(localTvRoots, _logger);
            if (!config.HygieneDryRun)
            {
                using var httpClient = _httpClientFactory?.CreateClient() ?? new HttpClient();
                httpClient.Timeout = TimeSpan.FromSeconds(10);
                await Jellyfin.Plugin.StreamHub.Providers.Consumet.EmbyEpisodeBoundsGuard.QuarantineOutOfBoundsEmbyEpisodesAsync(
                    localTvRoots,
                    "/data/.quarantine/invalid-emby-episodes",
                    httpClient,
                    _logger,
                    cancellationToken).ConfigureAwait(false);
            }
            if (_libraryManager != null)
            {
                await Jellyfin.Plugin.StreamHub.Providers.Consumet.EpisodeNumberRepairHelper.RepairMissingEpisodeNumbersInDbAsync(
                    _libraryManager,
                    _logger,
                    cancellationToken,
                    _providerManager,
                    _directoryService).ConfigureAwait(false);
            }

            if (_requestService != null)
            {
                await _requestService.SyncPendingRequestsAndRescueSeerrAsync(cancellationToken).ConfigureAwait(false);
            }

            if (_recommendationService != null && config.EnableAutoRecommendProvisioning)
            {
                await _recommendationService.RunAutoProvisionAsync(config, cancellationToken).ConfigureAwait(false);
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
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(2).Ticks,
            MaxRuntimeTicks = TimeSpan.FromMinutes(45).Ticks
        }
    ];
}
