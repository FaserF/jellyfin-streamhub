using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
        var totalSw = Stopwatch.StartNew();
        _logger.LogInformation("Starting StreamHub Library Metadata, Specials & Bounds Repair...");
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath)
            ? config.DedicatedStoragePath.Trim()
            : "/data/animekai";
        var canonicalTvRoots = Directory.Exists("/data/tv")
            ? new[] { "/data/tv" }
            : Directory.Exists("/data/merged/tv")
                ? new[] { "/data/merged/tv" }
                : Array.Empty<string>();

        // Run full-tree NFO sweeps only on local SSD storage to avoid sequential rclone cloud scans.
        if (Directory.Exists("/data/local/tv"))
        {
            var localSw = Stopwatch.StartNew();
            var localOnly = new[] { "/data/local/tv" };
            ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localOnly, _logger);
            ConsumetLibraryHygieneHelper.RepairStubEpisodeNfos(localOnly, _logger);
            ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(localOnly, _logger);
            _logger.LogInformation("Local SSD NFO hygiene completed in {ElapsedMs}ms.", localSw.ElapsedMilliseconds);
        }

        progress.Report(10);
        if (!config.HygieneDryRun && canonicalTvRoots.Length > 0)
        {
            var sw = Stopwatch.StartNew();
            using var httpClient = _httpClientFactory?.CreateClient() ?? new HttpClient();
            httpClient.Timeout = TimeSpan.FromSeconds(10);
            var qCount = await EmbyEpisodeBoundsGuard.QuarantineOutOfBoundsEmbyEpisodesAsync(
                canonicalTvRoots,
                "/data/.quarantine/invalid-emby-episodes",
                httpClient,
                _logger,
                cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Phase 1 (EmbyEpisodeBoundsGuard) finished in {ElapsedMs}ms (quarantined={Count}).", sw.ElapsedMilliseconds, qCount);
        }

        progress.Report(40);
        {
            var sw = Stopwatch.StartNew();
            var rCount = await EpisodeNumberRepairHelper.RepairMissingEpisodeNumbersInDbAsync(
                _libraryManager,
                _logger,
                cancellationToken,
                _providerManager,
                _directoryService).ConfigureAwait(false);
            _logger.LogInformation("Phase 2 (EpisodeNumberRepairHelper) finished in {ElapsedMs}ms (repaired={Count}).", sw.ElapsedMilliseconds, rCount);
        }

        progress.Report(70);
        {
            var sw = Stopwatch.StartNew();
            await AnimeInlineSpecialsLinker.SyncAllInlineSpecialsAndMoviesAsync(
                storageRoot,
                canonicalTvRoots,
                _logger,
                cancellationToken,
                _libraryManager).ConfigureAwait(false);
            _logger.LogInformation("Phase 3 (AnimeInlineSpecialsLinker) finished in {ElapsedMs}ms.", sw.ElapsedMilliseconds);
        }

        progress.Report(100);
        _logger.LogInformation("Completed StreamHub Library Metadata, Specials & Bounds Repair in {ElapsedMs}ms.", totalSw.ElapsedMilliseconds);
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
