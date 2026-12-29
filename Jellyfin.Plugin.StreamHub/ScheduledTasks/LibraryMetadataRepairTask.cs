using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Fast standalone scheduled task that repairs missing episode numbers, poisoned/incomplete
/// episode NFOs, Season 00 inline specials (isolating fan-edits), and quarantines invalid or
/// duplicate [EmbyEpisode-*] STRMs independently of the full Consumet sync task.
/// </summary>
public class LibraryMetadataRepairTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<LibraryMetadataRepairTask> _logger;
    private readonly IProviderManager? _providerManager;
    private readonly IDirectoryService? _directoryService;
    private readonly IHttpClientFactory? _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryMetadataRepairTask"/> class.
    /// </summary>
    public LibraryMetadataRepairTask(
        ILibraryManager libraryManager,
        ILogger<LibraryMetadataRepairTask> logger,
        IProviderManager? providerManager = null,
        IDirectoryService? directoryService = null,
        IHttpClientFactory? httpClientFactory = null)
    {
        _libraryManager = libraryManager;
        _logger = logger;
        _providerManager = providerManager;
        _directoryService = directoryService;
        _httpClientFactory = httpClientFactory;
    }

    /// <inheritdoc />
    public string Name => "StreamHub Library Metadata, Specials & Bounds Repair";

    /// <inheritdoc />
    public string Key => "StreamHubLibraryMetadataRepair";

    /// <inheritdoc />
    public string Description => "Repairs missing episode numbers, poisoned/incomplete episode NFOs, Season 00 inline specials (isolating fan-edits), and quarantines invalid/duplicate EmbyEpisode STRMs.";

    /// <inheritdoc />
    public string Category => "StreamHub";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting StreamHub Library Metadata, Specials & Bounds Repair...");
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath)
            ? config.DedicatedStoragePath.Trim()
            : "/data/animekai";
        var localTvRoots = new[] { "/data/merged/tv", "/data/tv" };

        progress.Report(0);
        ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localTvRoots, _logger);
        ConsumetLibraryHygieneHelper.RepairStubEpisodeNfos(localTvRoots, _logger);
        ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(localTvRoots, _logger);

        progress.Report(25);
        await AnimeInlineSpecialsLinker.SyncAllInlineSpecialsAndMoviesAsync(
            storageRoot,
            localTvRoots,
            _logger,
            cancellationToken,
            _libraryManager).ConfigureAwait(false);

        progress.Report(50);
        if (!config.HygieneDryRun)
        {
            using var httpClient = _httpClientFactory?.CreateClient() ?? new HttpClient();
            httpClient.Timeout = TimeSpan.FromSeconds(10);
            await EmbyEpisodeBoundsGuard.QuarantineOutOfBoundsEmbyEpisodesAsync(
                localTvRoots,
                "/data/.quarantine/invalid-emby-episodes",
                httpClient,
                _logger,
                cancellationToken).ConfigureAwait(false);
        }

        progress.Report(75);
        await EpisodeNumberRepairHelper.RepairMissingEpisodeNumbersInDbAsync(
            _libraryManager,
            _logger,
            cancellationToken,
            _providerManager,
            _directoryService).ConfigureAwait(false);

        progress.Report(100);
        _logger.LogInformation("Completed StreamHub Library Metadata, Specials & Bounds Repair.");
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = new TimeSpan(3, 15, 0).Ticks,
            MaxRuntimeTicks = TimeSpan.FromMinutes(20).Ticks
        }
    ];
}
