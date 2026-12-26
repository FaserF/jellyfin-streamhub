using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Provider for Consumet / AniCli HLS Scraper Gateway.
/// Bridges an external self-hosted Consumet container (e.g. gogoanime, zoro, animepahe) to stream any anime series via direct HLS (.m3u8).
/// </summary>
public partial class ConsumetStreamProvider : IAnimeStreamProvider
{
    internal static readonly AsyncLocal<string?> RequestedSlugContext = new();
    private const int MaxShowDirLocks = 512;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> ShowDirLocks = new(StringComparer.OrdinalIgnoreCase);

    private static SemaphoreSlim AcquireShowDirLock(string showDir)
    {
        if (ShowDirLocks.Count > MaxShowDirLocks)
        {
            foreach (var kv in ShowDirLocks)
            {
                if (kv.Value.CurrentCount == 1)
                {
                    ShowDirLocks.TryRemove(kv.Key, out _);
                }
            }
        }

        return ShowDirLocks.GetOrAdd(showDir, _ => new SemaphoreSlim(1, 1));
    }
    private readonly HttpClient _httpClient;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<ConsumetStreamProvider> _logger;
    private readonly YouTubeFanDubService? _youTubeFanDubService;
    private readonly ILibraryMonitor? _libraryMonitor;
    private readonly Services.Recommendations.RecommendationDismissalStore? _dismissalStore;
    private readonly Microsoft.AspNetCore.Http.IHttpContextAccessor? _httpContextAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConsumetStreamProvider"/> class.
    /// </summary>
    public ConsumetStreamProvider(
        HttpClient httpClient,
        ILibraryManager libraryManager,
        ILogger<ConsumetStreamProvider> logger,
        YouTubeFanDubService? youTubeFanDubService = null,
        ILibraryMonitor? libraryMonitor = null,
        Services.Recommendations.RecommendationDismissalStore? dismissalStore = null,
        Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null)
    {
        _httpClient = httpClient;
        _libraryManager = libraryManager;
        _logger = logger;
        _youTubeFanDubService = youTubeFanDubService;
        _libraryMonitor = libraryMonitor;
        _dismissalStore = dismissalStore;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc />
    public string ProviderId => "consumet";

    /// <inheritdoc />
    public string DisplayName => "Consumet HLS Gateway";

    /// <inheritdoc />
    public bool IsEnabled(PluginConfiguration config) => config.EnableConsumet;

    /// <inheritdoc />
    public async Task<ProviderSyncResult> SyncEpisodesAsync(SyncContext context, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var config = context.Configuration;
        var excludedTokens = ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        var subscribedShows = (config.ConsumetSubscribedShows ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, s))
            .ToArray();
        var subscribedSet = new HashSet<string>(subscribedShows, StringComparer.OrdinalIgnoreCase);

        var baseUrl = EnsureTrailingSlash(config.ConsumetApiUrl);
        if (string.IsNullOrWhiteSpace(config.ConsumetApiUrl) || baseUrl.Contains("api.consumet.org", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Consumet HLS Gateway requires a self-hosted or custom private API server; public api.consumet.org is decommissioned. Skipping sync.");
            return new ProviderSyncResult(ProviderId, DisplayName, true, 0, "Consumet skipped: requires a configured private or self-hosted API instance.");
        }

        var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "gogoanime" : config.ConsumetProvider.ToLowerInvariant();
        var singleSlug = RequestedSlugContext.Value;
        var requestedSlugs = string.IsNullOrWhiteSpace(singleSlug)
            ? Array.Empty<string>()
            : singleSlug.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var isTargetedRequest = requestedSlugs.Length > 0;
        var trendingSlugs = (!isTargetedRequest && config.EnableConsumetTrending)
            ? await ConsumetTrendingHelper.FetchTrendingSlugsAsync(_httpClient, baseUrl, provider, config.ConsumetTrendingFeed, config.ConsumetTrendingLimit, _logger, cancellationToken).ConfigureAwait(false)
            : new List<string>();
        var trendingSet = new HashSet<string>(trendingSlugs, StringComparer.OrdinalIgnoreCase);
        var shows = (isTargetedRequest
            ? requestedSlugs.Distinct(StringComparer.OrdinalIgnoreCase)
            : subscribedShows.Concat(trendingSlugs).Distinct(StringComparer.OrdinalIgnoreCase))
            .Where(s => !ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, s))
            .ToArray();
        if (shows.Length == 0)
        {
            return new ProviderSyncResult(ProviderId, DisplayName, true, 0, "Consumet enabled, but no subscribed or trending shows configured.");
        }

        var targetBaseDir = ResolveTargetDirectory(config, context.StorageRoot);
        Directory.CreateDirectory(targetBaseDir);
        var resolvedTvRootGlobal = string.Equals(targetBaseDir, context.StorageRoot, StringComparison.OrdinalIgnoreCase)
            ? AnimeStorageLinker.ResolveTvStorageRoot(targetBaseDir)
            : targetBaseDir;
        var tvDirIndex = BuildTvDirectoryIndex("/data/tv", resolvedTvRootGlobal);

        var totalSynced = 0;
        var isLocalProxy = baseUrl.Contains("consumet-proxy", StringComparison.OrdinalIgnoreCase) ||
                           baseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                           baseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(isLocalProxy ? 3 : 2, isLocalProxy ? 3 : 2);
        var completed = 0;

        var syncCtx = new SyncShowContext(
            config, context, baseUrl, provider, targetBaseDir, resolvedTvRootGlobal,
            tvDirIndex, subscribedSet, excludedTokens, isLocalProxy);

        var tasks = shows.Select(async (showSlug, i) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var synced = await SyncSingleShowAsync(showSlug, i, syncCtx, cancellationToken).ConfigureAwait(false);
                if (synced > 0)
                {
                    Interlocked.Add(ref totalSynced, synced);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogInformation(ex, "Could not sync Consumet anime {Show} from {Url}", showSlug, baseUrl);
            }
            finally
            {
                gate.Release();
                var done = Interlocked.Increment(ref completed);
                progress?.Report((double)done / shows.Length * 100.0);
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var globalExcluded = ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        var hygieneTvRoots = new[] { AnimeStorageLinker.ResolveTvStorageRoot(targetBaseDir), targetBaseDir, "/data/tv" };
        var hygieneMovieRoots = new[] { AnimeStorageLinker.ResolveMoviesStorageRoot(context.StorageRoot), "/data/movies" };
        ConsumetLibraryHygieneHelper.PruneExcludedFolders(hygieneTvRoots.Concat(hygieneMovieRoots), globalExcluded, _logger, skipStaticFanEdits: true);
        ConsumetLibraryHygieneHelper.PruneOversizedSeries(hygieneTvRoots, config.ConsumetMaxSyncEpisodes, _logger);
        ConsumetLibraryHygieneHelper.DeduplicateSeasonAndMovieStrms(hygieneTvRoots, hygieneMovieRoots, config.EnableMultiVersionFiles, _logger);

        if (config.EnableConsumetTrending && trendingSet.Count > 0)
        {
            var roots = new[] { AnimeStorageLinker.ResolveTvStorageRoot(targetBaseDir), AnimeStorageLinker.ResolveMoviesStorageRoot(context.StorageRoot), targetBaseDir };
            ConsumetTrendingHelper.PruneExpiredTrendingFolders(roots, subscribedSet, trendingSet, config.ConsumetTrendingGraceDays, _logger);
        }

        return new ProviderSyncResult(ProviderId, DisplayName, true, totalSynced, $"Consumet synced {totalSynced} episodes across {shows.Length} series ({trendingSet.Count} trending).");
    }
}
