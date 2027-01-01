using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Providers.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal sealed class EmulatedNzbJob
{
    public string NzoId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = "animekai";
    public string Status { get; set; } = "Queued";
    public string StoragePath { get; set; } = string.Empty;
    public long SizeBytes { get; set; } = 350_000_000;
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
}

/// <summary>
/// SABnzbd-compatible HTTP API emulation for Sonarr v4 and Radarr v5.
/// Fulfills grabbed AnimeKai NZBs as zero-storage .strm + enriched .nfo or remuxed .mkv files.
/// </summary>
public class AnimeDownloadEmulationService
{
    private static readonly object SubscribedShowsLock = new();
    private readonly ConcurrentDictionary<string, EmulatedNzbJob> _jobs = new();
    private readonly IAnimeSyncService _syncService;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor? _libraryMonitor;
    private readonly IEnumerable<IAnimeStreamProvider>? _providers;
    private readonly ILogger<AnimeDownloadEmulationService> _logger;
    private readonly AniListCatalog? _aniListCatalog;
    private readonly SourceRegistry? _sourceRegistry;
    private readonly TmdbCatalog? _tmdbCatalog;
    private readonly ConsumetDynamicDirectResolver? _dynamicDirectResolver;
    private readonly SeerrBridgeService? _seerrBridge;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeDownloadEmulationService"/> class.
    /// </summary>
    public AnimeDownloadEmulationService(
        IAnimeSyncService syncService,
        ILibraryManager libraryManager,
        ILogger<AnimeDownloadEmulationService> logger,
        IEnumerable<IAnimeStreamProvider>? providers = null,
        ILibraryMonitor? libraryMonitor = null,
        AniListCatalog? aniListCatalog = null,
        SourceRegistry? sourceRegistry = null,
        TmdbCatalog? tmdbCatalog = null,
        ConsumetDynamicDirectResolver? dynamicDirectResolver = null,
        SeerrBridgeService? seerrBridge = null)
    {
        _syncService = syncService;
        _libraryManager = libraryManager;
        _logger = logger;
        _providers = providers;
        _libraryMonitor = libraryMonitor;
        _aniListCatalog = aniListCatalog;
        _sourceRegistry = sourceRegistry;
        _tmdbCatalog = tmdbCatalog;
        _dynamicDirectResolver = dynamicDirectResolver;
        _seerrBridge = seerrBridge;
    }

    /// <summary>
    /// Enqueues a synthetic NZB XML payload sent by Sonarr/Radarr and fulfills it in the background.
    /// Returns null for non-StreamHub NZBs so real Usenet releases are never swallowed as fake jobs.
    /// </summary>
    public string? TryEnqueueNzb(string nzbXml, string? category, PluginConfiguration config)
    {
        var tokenStr = ExtractTokenFromNzb(nzbXml);
        var payload = NewznabIndexerService.DecodeToken(tokenStr);
        if (payload == null)
        {
            _logger.LogWarning("Rejected non-StreamHub NZB payload (category={Category}); real Usenet NZBs must go to SABnzbd.", category ?? "none");
            return null;
        }

        var nzoId = $"SABnzbd_nzo_{Guid.NewGuid():N}".Substring(0, 26);
        PruneExpiredJobs();
        var job = new EmulatedNzbJob
        {
            NzoId = nzoId,
            Name = $"{payload.ShowTitle} - S{payload.Season:D2}E{payload.Episode:D2}",
            Category = string.IsNullOrWhiteSpace(category) ? "animekai" : category,
            Status = "Downloading"
        };
        _jobs[nzoId] = job;

        _ = Task.Run(() => ProcessJobAsync(job, payload, config.Clone()));
        return nzoId;
    }

    /// <summary>
    /// Enqueues a synthetic NZB XML payload sent by Sonarr/Radarr and fulfills it in the background.
    /// </summary>
    public string EnqueueNzb(string nzbXml, string? category, PluginConfiguration config)
        => TryEnqueueNzb(nzbXml, category, config)
           ?? throw new InvalidOperationException("Only StreamHub synthetic NZBs are supported.");

    /// <summary>
    /// Returns SABnzbd-compatible queue JSON, optionally filtered by category.
    /// </summary>
    public object GetQueue(string? category = null)
    {
        var slots = _jobs.Values
            .Where(j => j.Status is "Queued" or "Downloading")
            .Where(j => MatchesCategory(j.Category, category))
            .Select(j => new
            {
                nzo_id = j.NzoId,
                filename = j.Name,
                cat = j.Category,
                status = j.Status,
                percentage = "50",
                mb = "350.00",
                mbleft = "175.00"
            })
            .ToArray();

        return new
        {
            queue = new
            {
                paused = false,
                noofslots = slots.Length,
                slots
            }
        };
    }

    /// <summary>
    /// Returns SABnzbd-compatible history JSON, optionally filtered by category.
    /// </summary>
    public object GetHistory(string? category = null)
    {
        var slots = _jobs.Values
            .Where(j => j.Status is "Completed" or "Failed")
            .Where(j => MatchesCategory(j.Category, category))
            .OrderByDescending(j => j.CompletedUtc ?? j.CreatedUtc)
            .Take(200)
            .Select(j => new
            {
                nzo_id = j.NzoId,
                name = j.Name,
                nzb_name = $"{j.Name}.nzb",
                category = j.Category,
                status = j.Status,
                storage = ArrStagingHelper.IsSafeStagingPath(j.StoragePath) ? j.StoragePath : string.Empty,
                bytes = j.SizeBytes,
                completed = new DateTimeOffset(j.CompletedUtc ?? DateTime.UtcNow).ToUnixTimeSeconds()
            })
            .ToArray();

        return new
        {
            history = new
            {
                noofslots = slots.Length,
                slots
            }
        };
    }

    private static bool MatchesCategory(string jobCategory, string? requestedCategory) =>
        string.IsNullOrWhiteSpace(requestedCategory) ||
        string.Equals(requestedCategory.Trim(), "*", StringComparison.Ordinal) ||
        string.Equals(jobCategory, requestedCategory.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns SABnzbd-compatible config JSON for Sonarr/Radarr validation.
    /// </summary>
    public object GetSabConfig(PluginConfiguration config)
    {
        var completeDir = ArrStagingHelper.ResolveStagingBase(config);

        return new
        {
            config = new
            {
                misc = new
                {
                    complete_dir = completeDir,
                    enable_tv_sorting = 0,
                    enable_movie_sorting = 0
                },
                categories = new[]
                {
                    new { name = "streamhub-tv", dir = completeDir },
                    new { name = "streamhub-movies", dir = completeDir },
                    new { name = "animekai-tv", dir = completeDir },
                    new { name = "animekai-movies", dir = completeDir },
                    new { name = "animekai", dir = completeDir },
                    new { name = "anime", dir = completeDir },
                    new { name = "tv", dir = completeDir },
                    new { name = "movies", dir = completeDir }
                }
            }
        };
    }

    private async Task ProcessJobAsync(EmulatedNzbJob job, NzbPayloadToken? payload, PluginConfiguration config)
    {
        try
        {
            if (payload == null ||
                string.Equals(payload.ShowSlug, "probe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(payload.EpisodeId, "probe", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("Rejected synthetic or empty NZB job '{Name}' (slug={Slug}).", job.Name, payload?.ShowSlug);
                job.Status = "Failed";
                job.CompletedUtc = DateTime.UtcNow;
                return;
            }

            if (string.Equals(payload.Source, "direct-anime", StringComparison.OrdinalIgnoreCase)
                && _aniListCatalog != null && _sourceRegistry != null
                && int.TryParse(payload.ShowSlug, out var aniListId) && aniListId > 0)
            {
                var specificEp = payload.Episode > 0 ? payload.Episode : (int?)null;
                var (jobDir, epsWritten) = await ArrStagingHelper.StageDirectAnimeAsync(
                    config, job.NzoId, aniListId, payload.ShowTitle, payload.Season, specificEp, _aniListCatalog, _sourceRegistry, _logger, CancellationToken.None).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(jobDir) && epsWritten > 0)
                {
                    NotifySeerrScan(config);
                    job.StoragePath = jobDir;
                    job.Status = "Completed";
                }
                else
                {
                    _logger.LogWarning(
                        "DirectAnime staging produced 0 episodes for {Job} (aniListId={AniListId}, S{Season:D2}E{Episode:D2}).",
                        job.Name,
                        aniListId,
                        Math.Max(1, payload.Season),
                        payload.Episode);
                    job.Status = "Failed";
                }

                job.CompletedUtc = DateTime.UtcNow;
                return;
            }

            if (string.Equals(payload.Source, "direct-film", StringComparison.OrdinalIgnoreCase))
            {
                var tmdbId = int.TryParse(payload.ShowSlug, out var parsedTmdb) ? parsedTmdb : 0;
                if (tmdbId <= 0)
                {
                    job.Status = "Failed";
                    job.CompletedUtc = DateTime.UtcNow;
                    return;
                }

                var safeFilmTitle = Sanitize(payload.ShowTitle);
                var filmName = payload.IsMovie
                    ? $"{safeFilmTitle}.strm"
                    : $"{safeFilmTitle} - S{Math.Max(1, payload.Season):D2}E{Math.Max(1, payload.Episode):D2}.strm";
                var filmUrl = DirectArrHelper.BuildSignedDirectFilmUrl(config, tmdbId, payload.IsMovie, Math.Max(1, payload.Season), Math.Max(1, payload.Episode));
                job.StoragePath = await ArrStagingHelper.StageStrmFileAsync(config, job.NzoId, filmName, filmUrl, CancellationToken.None).ConfigureAwait(false);
                NotifySeerrScan(config);
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
                return;
            }

            if (string.Equals(payload.Source, "moviestv", StringComparison.OrdinalIgnoreCase))
            {
                var streamUrl = MovieTvStreamProvider.BuildSignedStreamUrl(config, payload.Provider, payload.EpisodeId, payload.ShowSlug);
                var safeTitle = Sanitize(payload.ShowTitle);
                var strmName = payload.IsMovie
                    ? $"{safeTitle}.strm"
                    : $"{safeTitle} - S{payload.Season:D2}E{payload.Episode:D2}.strm";
                job.StoragePath = await ArrStagingHelper.StageStrmFileAsync(config, job.NzoId, strmName, streamUrl, CancellationToken.None).ConfigureAwait(false);
                NotifySeerrScan(config);
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
                return;
            }

            if (string.Equals(config.ArrFulfillmentMode, "MkvImport", StringComparison.OrdinalIgnoreCase))
            {
                var consumetUrl = string.IsNullOrWhiteSpace(config.ConsumetApiUrl) ? "http://consumet-proxy:3000" : config.ConsumetApiUrl;
                var cachedMkv = await MkvRemuxHelper.EnsureConsumetMkvAsync(consumetUrl, payload.Provider, payload.EpisodeId, "sub", _logger, CancellationToken.None, null, null, _dynamicDirectResolver).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(cachedMkv) || !File.Exists(cachedMkv))
                {
                    job.Status = "Failed";
                    job.CompletedUtc = DateTime.UtcNow;
                    return;
                }

                var jobDir = ArrStagingHelper.CreateJobStagingDir(config, job.NzoId);
                var destMkv = Path.Combine(jobDir, $"{Sanitize(job.Name)}.mkv");
                File.Copy(cachedMkv, destMkv, overwrite: true);

                job.StoragePath = jobDir;
                job.SizeBytes = new FileInfo(destMkv).Length;
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
                return;
            }

            var excludedTokens = ConsumetLibraryHygieneHelper.ParseExcludedTokens(Plugin.Instance?.Configuration.ConsumetExcludedShows ?? config.ConsumetExcludedShows);
            if (excludedTokens.Length > 0 &&
                (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, payload.ShowSlug) ||
                 ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, job.Name)))
            {
                _logger.LogInformation("Blocked *Arr grab for excluded show '{Title}' ({Slug}).", job.Name, payload.ShowSlug);
                job.Status = "Failed";
                job.CompletedUtc = DateTime.UtcNow;
                return;
            }

            // Fast path: single Consumet episode or movie already carries EpisodeId in the NZB token.
            // Stage directly into the per-job staging folder so Sonarr/Radarr imports cleanly without
            // creating duplicate Romaji folders in /data/animekai/ or failing when MKVs already exist.
            if (!string.IsNullOrWhiteSpace(payload.EpisodeId) && (payload.IsMovie || payload.Episode > 0))
            {
                var directStagedDir = await ArrStagingHelper.StageConsumetEpisodeDirectAsync(config, job.NzoId, payload, CancellationToken.None).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(directStagedDir))
                {
                    job.StoragePath = directStagedDir;
                    job.Status = "Completed";
                    job.CompletedUtc = DateTime.UtcNow;
                    NotifySeerrScan(config);
                    return;
                }
            }

            // Season-pack "Strm" mode: subscribe show in Consumet and sync directly into /data/animekai/
            lock (SubscribedShowsLock)
            {
                var currentShows = Plugin.Instance?.Configuration.ConsumetSubscribedShows ?? config.ConsumetSubscribedShows ?? string.Empty;
                var existing = currentShows
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();

                if (!existing.Contains(payload.ShowSlug, StringComparer.OrdinalIgnoreCase))
                {
                    existing.Add(payload.ShowSlug);
                    if (Plugin.Instance != null)
                    {
                        Plugin.Instance.Configuration.EnableConsumet = true;
                        Plugin.Instance.Configuration.ConsumetSubscribedShows = string.Join(",", existing);
                        Plugin.Instance.SaveConfiguration();
                    }
                }
            }

            var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? config.DedicatedStoragePath : "/data/animekai";
            var typedRoot = payload.IsMovie
                ? AnimeStorageLinker.ResolveMoviesStorageRoot(storageRoot)
                : AnimeStorageLinker.ResolveTvStorageRoot(storageRoot);
            var existingShowDir = ArrStagingHelper.ResolveShowDirectory(typedRoot, payload.ShowTitle, payload.ShowSlug, payload.IsMovie);
            var preStagedDir = ArrStagingHelper.StageConsumetStrmFromDirectory(config, job.NzoId, existingShowDir, payload);
            if (!string.IsNullOrWhiteSpace(preStagedDir))
            {
                job.StoragePath = preStagedDir;
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
                NotifySeerrScan(config);
                return;
            }

            var consumetProvider = _providers?.FirstOrDefault(p => string.Equals(p.ProviderId, "consumet", StringComparison.OrdinalIgnoreCase));
            int syncedEpisodes;
            if (consumetProvider != null && !string.IsNullOrWhiteSpace(payload.ShowSlug))
            {
                var singleConfig = config.Clone();
                singleConfig.EnableConsumet = true;
                singleConfig.EnableConsumetTrending = false;
                singleConfig.ConsumetSubscribedShows = payload.ShowSlug;
                var syncRes = await consumetProvider.SyncEpisodesAsync(new SyncContext(singleConfig, storageRoot, config.EnableSymlink), null, CancellationToken.None).ConfigureAwait(false);
                syncedEpisodes = syncRes.EpisodesSynced;
            }
            else
            {
                var allRes = await _syncService.SyncAllAsync("consumet", CancellationToken.None).ConfigureAwait(false);
                syncedEpisodes = allRes.TotalEpisodesSynced;
            }
            var showDir = ArrStagingHelper.ResolveShowDirectory(typedRoot, payload.ShowTitle, payload.ShowSlug, payload.IsMovie);
            var stagedDir = ArrStagingHelper.StageConsumetStrmFromDirectory(config, job.NzoId, showDir, payload);
            if (string.IsNullOrWhiteSpace(stagedDir))
            {
                _logger.LogWarning(
                    "Consumet staging found no matching .strm for {Job} (slug={Slug}, showDir={ShowDir}, synced={Synced}, S{Season:D2}E{Episode:D2}).",
                    job.Name,
                    payload.ShowSlug,
                    showDir,
                    syncedEpisodes,
                    Math.Max(1, payload.Season),
                    payload.Episode);
            }

            job.StoragePath = stagedDir;
            job.Status = string.IsNullOrWhiteSpace(stagedDir) ? "Failed" : "Completed";
            job.CompletedUtc = DateTime.UtcNow;
            if (syncedEpisodes > 0)
            {
                NotifySeerrScan(config);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AnimeKai *Arr download emulation failed for {Job}", job.Name);
            job.Status = "Failed";
            job.CompletedUtc = DateTime.UtcNow;
        }
    }

    private void NotifySeerrScan(PluginConfiguration config)
    {
        if (_seerrBridge is null || string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _seerrBridge.TriggerSeerrAvailabilityScanAsync(config, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Post-fulfillment Seerr availability scan failed");
            }
        });
    }

    private void TriggerTargetedScan(string targetPath)
    {
        if (_libraryMonitor != null)
        {
            _libraryMonitor.ReportFileSystemChanged(targetPath);
        }
        else
        {
            _logger.LogDebug("Skipping global ValidateMediaLibrary fallback for {Path} (no ILibraryMonitor).", targetPath);
        }
    }

    private static string? ExtractTokenFromNzb(string nzbXml)
    {
        try
        {
            var doc = XDocument.Parse(nzbXml);
            return doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "meta" &&
                    string.Equals(e.Attribute("type")?.Value, "animekai-token", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    internal void AddJobForTest(EmulatedNzbJob job) => _jobs[job.NzoId] = job;

    internal void PruneExpiredJobs()
    {
        var cutoff = DateTime.UtcNow.AddHours(-48);
        foreach (var kv in _jobs)
        {
            if (kv.Value.CompletedUtc is { } done && done < cutoff)
            {
                _jobs.TryRemove(kv.Key, out _);
            }
        }
    }

    private static string Sanitize(string name) => ArrStagingHelper.SanitizeSegment(name);
}
