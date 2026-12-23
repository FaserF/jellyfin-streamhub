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
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MigrateConsumetToDirectTask> _logger;

    public MigrateConsumetToDirectTask(
        DirectStrmMigrationService migrationService,
        IHttpClientFactory httpClientFactory,
        ILogger<MigrateConsumetToDirectTask> logger)
    {
        _migrationService = migrationService;
        _httpClientFactory = httpClientFactory;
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
        var tvRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config);
        var excludedTokens = (config.ConsumetExcludedShows ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var dataDir = Plugin.Instance?.DataFolderPath ?? Path.GetTempPath();
        var (protectedTmdb, protectedTvdb) = config.AllowDeleteRequestedMedia
            ? (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase))
            : await SeerrRequestGuard.LoadRequestedIdsAsync(
                config,
                _httpClientFactory.CreateClient(),
                _logger,
                cancellationToken).ConfigureAwait(false);

        bool IsProtectedDir(string dir) =>
            SeerrRequestGuard.IsProtected(
                CanonicalTvRootHelper.ReadSeriesIds(dir),
                config.AllowDeleteRequestedMedia,
                protectedTmdb,
                protectedTvdb);

        void RecordTombstone(string path, string reason, CanonicalTvRootHelper.SeriesIds? ids) =>
            SeerrRequestGuard.AppendTombstone(dataDir, path, reason, ids);

        var prunedExcluded = Providers.Consumet.ConsumetLibraryHygieneHelper.PruneExcludedFolders(
            tvRoots,
            excludedTokens,
            _logger,
            IsProtectedDir,
            RecordTombstone,
            config.HygieneDryRun);
        progress.Report(15);

        cancellationToken.ThrowIfCancellationRequested();
        var relocatedSequels = config.HygieneDryRun
            ? 0
            : Providers.Consumet.ConsumetLibraryHygieneHelper.RelocateMisfiledSequelEpisodes(tvRoots, _logger);
        cancellationToken.ThrowIfCancellationRequested();
        var relocatedRootEpisodes = config.HygieneDryRun
            ? 0
            : Providers.Consumet.ConsumetLibraryHygieneHelper.RelocateRootLevelSeasonEpisodes(tvRoots, _logger);
        cancellationToken.ThrowIfCancellationRequested();
        var canonicalizedEpisodes = config.HygieneDryRun
            ? 0
            : Providers.Consumet.ConsumetLibraryHygieneHelper.CanonicalizeReleaseEpisodeFileNames(tvRoots, _logger);
        var migratedHls = Providers.Consumet.ConsumetLibraryHygieneHelper.MigrateConsumetMkvStrmsToHls(
            tvRoots,
            config.ConsumetPreferredAudio,
            _logger,
            dryRun: config.HygieneDryRun,
            cancellationToken);
        progress.Report(25);

        var (mergedFiles, removedCrossDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(
            tvRoots,
            _logger,
            IsProtectedDir,
            RecordTombstone,
            config.HygieneDryRun);
        progress.Report(40);

        var brokenNfosRemoved = config.HygieneDryRun
            ? 0
            : Providers.Consumet.ConsumetLibraryHygieneHelper.RepairOrRemoveBrokenEpisodeNfos(tvRoots, _logger);
        if (!config.HygieneDryRun)
        {
            brokenNfosRemoved += Providers.Consumet.ConsumetLibraryHygieneHelper.RepairStubEpisodeNfos(tvRoots, _logger);
            Providers.Consumet.ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(tvRoots, _logger);
        }
        progress.Report(55);

        var report = await _migrationService.MigrateConsumetToDirectAsync(config, dryRun: config.HygieneDryRun, cancellationToken).ConfigureAwait(false);
        progress.Report(80);

        var audit = await _migrationService.AuditAndRepairDirectStrmsAsync(config, dryRun: config.HygieneDryRun, cancellationToken).ConfigureAwait(false);
        var collapsedDups = config.HygieneDryRun
            ? 0
            : Providers.Consumet.ConsumetLibraryHygieneHelper.DeduplicateSeasonAndMovieStrms(
                tvRoots,
                Array.Empty<string>(),
                config.EnableMultiVersionFiles,
                _logger);

        _logger.LogInformation(
            "MigrateConsumetToDirectTask completed (dryRun={DryRun}): protectedIds={Protected}, prunedExcluded={Pruned}, relocatedSequels={Relocated}, relocatedRootEpisodes={RootEps}, canonicalizedEpisodes={CanonEps}, migratedHls={MigratedHls}, consolidatedMerged={Merged}, consolidatedDups={CDups}, consolidatedDirs={CDirs}, brokenNfosRemoved={Nfos}, scanned={Scanned}, converted={Converted}, kept={Kept}, auditRepaired={AuditRepaired}, collapsedDups={Collapsed}",
            config.HygieneDryRun,
            protectedTmdb.Count + protectedTvdb.Count,
            prunedExcluded,
            relocatedSequels,
            relocatedRootEpisodes,
            canonicalizedEpisodes,
            migratedHls,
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
