using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities.TV;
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
        var animekaiTvRoot = AnimeStorageLinker.ResolveTvStorageRoot(storageRoot);
        var localHygieneRoots = new List<string>();
        if (Directory.Exists("/data/local/tv")) localHygieneRoots.Add("/data/local/tv");
        if (!string.IsNullOrWhiteSpace(animekaiTvRoot) && Directory.Exists(animekaiTvRoot) &&
            !string.Equals(animekaiTvRoot, "/data/tv", StringComparison.OrdinalIgnoreCase))
        {
            localHygieneRoots.Add(animekaiTvRoot);
        }

        if (localHygieneRoots.Count > 0)
        {
            var localSw = Stopwatch.StartNew();
            ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localHygieneRoots, _logger);
            ConsumetLibraryHygieneHelper.RepairStubEpisodeNfos(localHygieneRoots, _logger);
            ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(localHygieneRoots, _logger);
            var removedStubs = RemoveStaleAnimeKaiStubTvShowNfos(localHygieneRoots, _logger);
            _logger.LogInformation("Local SSD NFO hygiene completed in {ElapsedMs}ms (staleShowNfos={Stubs}).", localSw.ElapsedMilliseconds, removedStubs);
        }

        // Phase 0.5: Consolidate cross-root duplicate series (/data/animekai/tv -> /data/tv) using DB ProviderIds
        // and prune stale Jellyfin DB items pointing to deleted files under /data/animekai/tv.
        if (canonicalTvRoots.Length > 0 &&
            !string.IsNullOrWhiteSpace(animekaiTvRoot) &&
            Directory.Exists(animekaiTvRoot) &&
            !string.Equals(canonicalTvRoots[0], animekaiTvRoot, StringComparison.OrdinalIgnoreCase))
        {
            var dupSw = Stopwatch.StartNew();
            var preloadedSeries = LibraryQueryHelper.GetItemsPaged(
                _libraryManager,
                new MediaBrowser.Controller.Entities.InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.Series },
                    IsVirtualItem = false,
                    Recursive = true
                }).OfType<Series>().ToList();
            var preloadedIds = BuildSeriesIdLookup(preloadedSeries);
            var consolidateRoots = CanonicalTvRootHelper.DeduplicateCanonicalPaths(new[] { canonicalTvRoots[0], animekaiTvRoot });
            var (mergedFiles, removedCrossDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(
                consolidateRoots,
                _logger,
                dryRun: config.HygieneDryRun,
                preloadedIds: preloadedIds);
            var prunedEmbyOverlap = config.HygieneDryRun ? 0 : RemoveAnimeKaiDuplicatesOfSameLibraryEmbySeries(animekaiTvRoot, preloadedSeries);
            var prunedDb = config.HygieneDryRun ? 0 : PruneMissingAnimeKaiDbItems(animekaiTvRoot, preloadedSeries);
            _logger.LogInformation(
                "Phase 0.5 (DuplicateSeriesConsolidation) finished in {ElapsedMs}ms (merged={Merged}, removedDups={Dups}, removedDirs={Dirs}, embyOverlap={EmbyOverlap}, prunedDb={Pruned}).",
                dupSw.ElapsedMilliseconds,
                mergedFiles,
                removedCrossDups,
                removedDirs,
                prunedEmbyOverlap,
                prunedDb);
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
            await AnimeInlineSpecialsLinker.SyncAllInlineSpecialsAndMoviesAsync(
                storageRoot,
                canonicalTvRoots,
                _logger,
                cancellationToken,
                _libraryManager).ConfigureAwait(false);
            _logger.LogInformation("Phase 2 (AnimeInlineSpecialsLinker) finished in {ElapsedMs}ms.", sw.ElapsedMilliseconds);
        }

        progress.Report(70);
        {
            var sw = Stopwatch.StartNew();
            var rCount = await EpisodeNumberRepairHelper.RepairMissingEpisodeNumbersInDbAsync(
                _libraryManager,
                _logger,
                cancellationToken,
                _providerManager,
                _directoryService).ConfigureAwait(false);
            _logger.LogInformation("Phase 3 (EpisodeNumberRepairHelper) finished in {ElapsedMs}ms (repaired={Count}).", sw.ElapsedMilliseconds, rCount);
        }

        if (!config.HygieneDryRun && _providerManager != null)
        {
            progress.Report(85);
            var sw = Stopwatch.StartNew();
            var uCount = await UnrefreshedItemRepairHelper.RefreshUnrefreshedContainersAsync(
                _libraryManager,
                _providerManager,
                _directoryService,
                _logger,
                cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Phase 3.5 (UnrefreshedItemRepairHelper) finished in {ElapsedMs}ms (refreshed={Count}).", sw.ElapsedMilliseconds, uCount);
        }

        if (!config.HygieneDryRun)
        {
            var signedCount = SignUnsignedDirectStreamStrms(config, storageRoot);
            if (signedCount > 0)
            {
                _logger.LogInformation("Phase 4 (DirectStreamStrmSigner) signed {Count} unsigned DirectStream .strm file(s).", signedCount);
            }
        }

        progress.Report(100);
        _logger.LogInformation("Completed StreamHub Library Metadata, Specials & Bounds Repair in {ElapsedMs}ms.", totalSw.ElapsedMilliseconds);
    }

    internal static int SignUnsignedDirectStreamStrms(PluginConfiguration config, params string[] extraRoots)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "/data/animekai", "/data/streams" };
        foreach (var r in extraRoots)
        {
            if (!string.IsNullOrWhiteSpace(r))
            {
                roots.Add(r.Trim());
            }
        }

        var updated = 0;
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*.strm", SearchOption.AllDirectories))
            {
                try
                {
                    var raw = File.ReadAllText(file).Trim();
                    if (!raw.Contains("/StreamHub/DirectStream/", StringComparison.OrdinalIgnoreCase)
                        || raw.Contains("sig=", StringComparison.OrdinalIgnoreCase)
                        || !Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                    {
                        continue;
                    }

                    var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
                    string? sig = null;
                    if (uri.AbsolutePath.EndsWith("/DirectStream/anime", StringComparison.OrdinalIgnoreCase)
                        && query.TryGetValue("aniListId", out var aniId) && !string.IsNullOrWhiteSpace(aniId))
                    {
                        var epVal = query.TryGetValue("ep", out var epQ) && !string.IsNullOrWhiteSpace(epQ) ? epQ.ToString() : "1";
                        sig = Controllers.MovieTvController.CreatePermanentSignature(config, "direct-anime", epVal, aniId.ToString());
                    }
                    else if (uri.AbsolutePath.EndsWith("/DirectStream/film", StringComparison.OrdinalIgnoreCase)
                        && query.TryGetValue("tmdbId", out var tmdbId) && !string.IsNullOrWhiteSpace(tmdbId))
                    {
                        var kind = query.TryGetValue("kind", out var kQ) ? kQ.ToString() : "movie";
                        var epKey = string.Equals(kind, "tv", StringComparison.OrdinalIgnoreCase)
                            ? $"{(query.TryGetValue("season", out var sQ) ? sQ.ToString() : "1")}:{(query.TryGetValue("ep", out var eQ) ? eQ.ToString() : "1")}"
                            : "movie";
                        sig = Controllers.MovieTvController.CreatePermanentSignature(config, "direct-film", epKey, tmdbId.ToString());
                    }

                    if (sig is null)
                    {
                        continue;
                    }

                    var basePart = System.Text.RegularExpressions.Regex.Replace(raw, @"[?&]exp=[^&]*", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!basePart.Contains('?', StringComparison.Ordinal))
                    {
                        basePart = basePart.Replace('&', '?');
                    }

                    var sep = basePart.Contains('?', StringComparison.Ordinal) ? "&" : "?";
                    File.WriteAllText(file, $"{basePart}{sep}exp=0&sig={sig}", new System.Text.UTF8Encoding(false));
                    updated++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip locked/inaccessible files
                }
            }
        }

        return updated;
    }

    private Dictionary<string, CanonicalTvRootHelper.SeriesIds> BuildSeriesIdLookup(IReadOnlyList<Series> seriesList)
    {
        var map = new Dictionary<string, CanonicalTvRootHelper.SeriesIds>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in seriesList)
        {
            if (string.IsNullOrWhiteSpace(s.Path) || s.ProviderIds == null) continue;
            s.ProviderIds.TryGetValue("Tmdb", out var tmdb);
            s.ProviderIds.TryGetValue("Tvdb", out var tvdb);
            s.ProviderIds.TryGetValue("Imdb", out var imdb);
            s.ProviderIds.TryGetValue("AniList", out var anilist);
            var ids = new CanonicalTvRootHelper.SeriesIds(tmdb, tvdb, imdb, anilist);
            if (!ids.HasAny) continue;

            var trimmed = Path.TrimEndingDirectorySeparator(s.Path);
            map[trimmed] = ids;
            var folderName = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(folderName))
            {
                map.TryAdd(folderName, ids);
            }
        }

        return map;
    }

    private int RemoveAnimeKaiDuplicatesOfSameLibraryEmbySeries(string animekaiTvRoot, IReadOnlyList<Series> seriesList)
    {
        var akPrefix = Path.TrimEndingDirectorySeparator(animekaiTvRoot).Replace('\\', '/') + "/";
        var sharedEmbyPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var vf in _libraryManager.GetVirtualFolders())
            {
                var locs = vf.Locations ?? Array.Empty<string>();
                if (!locs.Any(l => string.Equals(Path.TrimEndingDirectorySeparator(l).Replace('\\', '/'), akPrefix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                foreach (var loc in locs)
                {
                    var normLoc = Path.TrimEndingDirectorySeparator(loc).Replace('\\', '/');
                    if (normLoc.Contains("/emby/profiles/", StringComparison.OrdinalIgnoreCase))
                    {
                        sharedEmbyPrefixes.Add(normLoc + "/");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not inspect virtual folders for AnimeKai/Emby overlap.");
            return 0;
        }

        if (sharedEmbyPrefixes.Count == 0)
        {
            return 0;
        }

        var embyIdKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in seriesList)
        {
            if (string.IsNullOrWhiteSpace(s.Path) || s.ProviderIds == null) continue;
            var normPath = s.Path.Replace('\\', '/');
            if (!sharedEmbyPrefixes.Any(p => normPath.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var key in new[] { "Tvdb", "Tmdb", "Imdb" })
            {
                if (s.ProviderIds.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
                {
                    embyIdKeys.Add($"{key}:{val.Trim()}");
                }
            }
        }

        if (embyIdKeys.Count == 0)
        {
            return 0;
        }

        var removed = 0;
        foreach (var s in seriesList)
        {
            if (string.IsNullOrWhiteSpace(s.Path) || s.ProviderIds == null) continue;
            var normPath = s.Path.Replace('\\', '/');
            if (!normPath.StartsWith(akPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            var matchesEmby = new[] { "Tvdb", "Tmdb", "Imdb" }.Any(k =>
                s.ProviderIds.TryGetValue(k, out var val) &&
                !string.IsNullOrWhiteSpace(val) &&
                embyIdKeys.Contains($"{k}:{val.Trim()}"));
            if (!matchesEmby) continue;

            if (CanonicalTvRootHelper.HasRealVideo(s.Path))
            {
                _logger.LogDebug("Skipping AnimeKai Emby-overlap folder {Path} because it contains real video files.", s.Path);
                continue;
            }

            try
            {
                Directory.Delete(s.Path, recursive: true);
                removed++;
                _logger.LogInformation("Removed duplicate AnimeKai series folder {Path} (already in same library via Emby profile).", s.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not remove duplicate AnimeKai series folder {Path}.", s.Path);
            }
        }

        return removed;
    }

    private int PruneMissingAnimeKaiDbItems(string animekaiTvRoot, IReadOnlyList<Series> seriesList)
    {
        var prefix = Path.TrimEndingDirectorySeparator(animekaiTvRoot).Replace('\\', '/') + "/";
        var removed = 0;
        var episodes = LibraryQueryHelper.GetItemsPaged(
            _libraryManager,
            new MediaBrowser.Controller.Entities.InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                IsVirtualItem = false,
                Recursive = true
            }).OfType<Episode>().ToList();

        foreach (var ep in episodes)
        {
            if (string.IsNullOrWhiteSpace(ep.Path)) continue;
            var norm = ep.Path.Replace('\\', '/');
            if (!norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(ep.Path)) continue;

            try
            {
                _libraryManager.DeleteItem(ep, new DeleteOptions { DeleteFileLocation = false }, true);
                removed++;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not prune missing AnimeKai episode DB item {Path}", ep.Path);
            }
        }

        foreach (var s in seriesList)
        {
            if (string.IsNullOrWhiteSpace(s.Path)) continue;
            var norm = s.Path.Replace('\\', '/');
            if (!norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (Directory.Exists(s.Path)) continue;

            try
            {
                _libraryManager.DeleteItem(s, new DeleteOptions { DeleteFileLocation = false }, true);
                removed++;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not prune missing AnimeKai series DB item {Path}", s.Path);
            }
        }

        return removed;
    }

    internal static int RemoveStaleAnimeKaiStubTvShowNfos(IEnumerable<string> tvRoots, ILogger? logger = null)
    {
        var removed = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && r.Replace('\\', '/').Contains("/local/tv", StringComparison.OrdinalIgnoreCase) && Directory.Exists(r)))
        {
            foreach (var showDir in Directory.EnumerateDirectories(root))
            {
                var nfoPath = Path.Combine(showDir, "tvshow.nfo");
                if (!File.Exists(nfoPath)) continue;
                try
                {
                    var xml = File.ReadAllText(nfoPath);
                    var isAnimeKaiStub = xml.Contains("<studio>Anime Kai &amp; Fan-Edits</studio>", StringComparison.OrdinalIgnoreCase)
                        || xml.Contains("<studio>Anime Kai & Fan-Edits</studio>", StringComparison.OrdinalIgnoreCase);
                    var hasEmptyPlot = xml.Contains("<plot></plot>", StringComparison.OrdinalIgnoreCase)
                        || xml.Contains("<plot />", StringComparison.OrdinalIgnoreCase)
                        || xml.Contains("<plot/>", StringComparison.OrdinalIgnoreCase);
                    if (!isAnimeKaiStub || !hasEmptyPlot) continue;
                    File.Delete(nfoPath);
                    removed++;
                    logger?.LogInformation("Removed stale empty-plot Anime Kai tvshow.nfo stub: {Path}", nfoPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger?.LogDebug(ex, "Could not inspect/remove stale tvshow.nfo {Path}", nfoPath);
                }
            }
        }

        return removed;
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
