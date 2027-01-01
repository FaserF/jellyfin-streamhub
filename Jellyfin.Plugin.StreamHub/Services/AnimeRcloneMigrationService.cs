using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Scans Google Drive rclone / cloud_pool directories for anime series &amp; movies,
/// compares local quality &amp; languages against AnimeKai HLS (.strm), supports Dry-Run
/// reporting with warnings, and performs confirmed storage migration.
/// </summary>
public partial class AnimeRcloneMigrationService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".ts", ".webm" };

    private static readonly Regex SeasonEpRegex = new(@"S(?<s>\d{1,2})E(?<e>\d{1,3})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ILibraryManager _libraryManager;
    private readonly IAnimeSyncService _syncService;
    private readonly HttpClient _httpClient;
    private readonly ILogger<AnimeRcloneMigrationService> _logger;
    private static readonly ConcurrentDictionary<string, MigrationReport> _plans = new(StringComparer.Ordinal);
    private static string? _latestPlanId;

    public AnimeRcloneMigrationService(
        ILibraryManager libraryManager,
        IAnimeSyncService syncService,
        HttpClient httpClient,
        ILogger<AnimeRcloneMigrationService> logger)
    {
        _libraryManager = libraryManager;
        _syncService = syncService;
        _httpClient = httpClient;
        _logger = logger;
    }

    public MigrationReport? GetLatestReport() =>
        _latestPlanId != null && _plans.TryGetValue(_latestPlanId, out var r) ? r : null;

    public async Task<MigrationReport> RunDryRunAsync(MigrationDryRunRequest request, CancellationToken cancellationToken = default)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var sourceRoot = string.IsNullOrWhiteSpace(request.SourceRoot) ? "/data/cloud_pool" : request.SourceRoot.TrimEnd('/');
        var targetRoot = _syncService.ResolveDedicatedStorageRoot();
        var baseUrl = EnsureTrailingSlash(config.ConsumetApiUrl);
        var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant();

        var report = new MigrationReport
        {
            PlanId = Guid.NewGuid().ToString("N")[..12],
            CreatedUtc = DateTime.UtcNow,
            DryRun = true,
            SourceRoot = sourceRoot,
            TargetRoot = targetRoot
        };

        if (string.IsNullOrWhiteSpace(baseUrl) || baseUrl.Contains("api.consumet.org", StringComparison.OrdinalIgnoreCase))
        {
            report.Errors.Add("ConsumetApiUrl is not configured to a valid consumet-proxy instance.");
            return report;
        }

        var candidates = DiscoverCloudPoolAnime(sourceRoot, request.IncludeSeries, request.IncludeMovies);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var titlePlan = await AnalyzeCandidateAsync(candidate, baseUrl, provider, targetRoot, cancellationToken).ConfigureAwait(false);
                report.Titles.Add(titlePlan);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Migration dry-run failed for {Title}", LogSanitizer.Sanitize(candidate.Title));
                report.Errors.Add($"{candidate.Title}: {ex.Message}");
            }
        }

        RecalculateSummary(report);
        _plans[report.PlanId] = report;
        if (_plans.Count > 32)
        {
            foreach (var k in _plans.OrderBy(x => x.Value.CreatedUtc).Take(_plans.Count - 32).Select(x => x.Key).ToList())
            {
                _plans.TryRemove(k, out _);
            }
        }

        _latestPlanId = report.PlanId;
        return report;
    }

    public async Task<MigrationReport> ExecuteMigrationAsync(MigrationExecuteRequest request, CancellationToken cancellationToken = default)
    {
        if (!request.ConfirmDelete)
        {
            throw new InvalidOperationException("ConfirmDelete must be true to execute migration and delete source files.");
        }

        if (string.IsNullOrWhiteSpace(request.PlanId) || !_plans.TryGetValue(request.PlanId, out var dryReport))
        {
            throw new KeyNotFoundException($"Migration plan '{request.PlanId}' was not found. Run DryRun first.");
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var baseUrl = EnsureTrailingSlash(config.ConsumetApiUrl);
        var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant();
        var overrides = new HashSet<string>(request.OverrideKeys ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var titleFilter = request.TitleKeys is { Count: > 0 }
            ? new HashSet<string>(request.TitleKeys, StringComparer.OrdinalIgnoreCase)
            : null;

        var execReport = new MigrationReport
        {
            PlanId = dryReport.PlanId,
            CreatedUtc = DateTime.UtcNow,
            DryRun = false,
            SourceRoot = dryReport.SourceRoot,
            TargetRoot = dryReport.TargetRoot
        };

        var subscribedSlugs = (config.ConsumetSubscribedShows ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var anyMigrated = false;
        var verifiedSlugs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var title in dryReport.Titles)
        {
            if (titleFilter != null && !titleFilter.Contains(title.Key))
            {
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var clonedTitle = CloneTitlePlan(title);
            execReport.Titles.Add(clonedTitle);

            var titleOverride = overrides.Contains(title.Key);
            var migratedForTitle = 0;

            foreach (var item in clonedTitle.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isApproved = item.Decision == MigrationDecision.Eligible ||
                                 (item.Decision == MigrationDecision.WarnBetterQuality && (titleOverride || overrides.Contains(item.ItemKey)));
                if (!isApproved || string.IsNullOrWhiteSpace(item.ConsumetEpisodeId) || string.IsNullOrWhiteSpace(item.TargetStrmPath))
                {
                    continue;
                }

                var strmUrl = ConsumetMetadataEnricher.BuildConsumetStrmUrl(item.ConsumetEpisodeId, baseUrl, provider, config.PublicServerUrl);
                var verifyKey = $"{title.ConsumetSlug ?? title.Key}:S{item.SeasonNumber:D2}";
                if (!verifiedSlugs.TryGetValue(verifyKey, out var reachable))
                {
                    reachable = await VerifyStreamReachableAsync(item.ConsumetEpisodeId, baseUrl, provider, cancellationToken).ConfigureAwait(false);
                    verifiedSlugs[verifyKey] = reachable;
                }
                if (!reachable)
                {
                    execReport.Errors.Add($"Stream verification failed for {title.Title} S{item.SeasonNumber:D2}E{item.EpisodeNumber:D2}; source preserved.");
                    continue;
                }

                var targetDir = Path.GetDirectoryName(item.TargetStrmPath)!;
                Directory.CreateDirectory(targetDir);
                var fileBase = Path.GetFileNameWithoutExtension(item.TargetStrmPath);
                await ConsumetMetadataEnricher.WriteMultiVersionStrmAsync(targetDir, fileBase, strmUrl, item.AnimeKaiHasDub, cancellationToken).ConfigureAwait(false);

                if (File.Exists(item.LocalPath))
                {
                    try
                    {
                        DeleteSourceWithSidecars(item.LocalPath, title.SourceDir);
                        execReport.Summary.DeletedSourceFiles++;
                        execReport.Summary.FreedBytes += item.SizeBytes;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Failed to delete source file {Path}", item.LocalPath);
                        execReport.Errors.Add($"Delete failed for {item.LocalPath}: {ex.Message}");
                    }
                }

                item.Decision = MigrationDecision.AlreadyMigrated;
                migratedForTitle++;
                execReport.Summary.MigratedItems++;
                anyMigrated = true;
            }

            if (migratedForTitle > 0 && !string.IsNullOrWhiteSpace(title.ConsumetSlug))
            {
                subscribedSlugs.Add(title.ConsumetSlug);
                try
                {
                    CopyArtworkAndNfoIfMissing(title.SourceDir, title.TargetDir, title.MediaType == "Movie");
                    CleanupEmptyDirectories(title.SourceDir);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Post-migration cleanup failed for {Dir}", title.SourceDir);
                    execReport.Errors.Add($"Cleanup warning for {title.Title}: {ex.Message}");
                }
            }
        }

        if (anyMigrated)
        {
            config.ConsumetSubscribedShows = string.Join(",", subscribedSlugs.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
            Plugin.Instance?.SaveConfiguration();
            if (config.AutoRegisterLibraryPath)
            {
                AnimeStorageLinker.EnsureStoragePathInLibrary(_libraryManager, dryReport.TargetRoot, _logger);
            }
        }

        RecalculateSummary(execReport);
        if (titleFilter == null)
        {
            _plans[execReport.PlanId] = execReport;
        }
        _latestPlanId = execReport.PlanId;
        return execReport;
    }

    private List<CandidateTitle> DiscoverCloudPoolAnime(string sourceRoot, bool includeSeries, bool includeMovies)
    {
        var results = new List<CandidateTitle>();
        var items = LibraryQueryHelper.GetItemsPaged(
            _libraryManager,
            new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series, BaseItemKind.Movie },
                Recursive = true
            });
        if (items is null || items.Count == 0)
        {
            return results;
        }

        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var isSeries = item is Series;
            var isMovie = item is Movie;
            if ((isSeries && !includeSeries) || (isMovie && !includeMovies)) continue;
            if (string.IsNullOrWhiteSpace(item.Path)) continue;

            var cloudDir = ResolveCloudPoolDir(item.Path, sourceRoot, isMovie);
            if (string.IsNullOrWhiteSpace(cloudDir) || !Directory.Exists(cloudDir) || !seenDirs.Add(cloudDir)) continue;

            var nfoPath = Path.Combine(cloudDir, isMovie ? "movie.nfo" : "tvshow.nfo");
            var nfoContent = File.Exists(nfoPath) ? File.ReadAllText(nfoPath) : null;
            var hasAnimeId = item.ProviderIds.Keys.Any(k =>
                k.Contains("AniList", StringComparison.OrdinalIgnoreCase) ||
                k.Contains("AniDB", StringComparison.OrdinalIgnoreCase) ||
                k.Contains("MAL", StringComparison.OrdinalIgnoreCase));

            if (!AnimeQualityComparer.IsAnime(item.Genres, item.Tags, nfoContent, hasAnimeId))
            {
                continue;
            }

            results.Add(new CandidateTitle(
                item,
                item.Name ?? Path.GetFileName(cloudDir),
                isMovie ? "Movie" : "Series",
                cloudDir,
                item.GetProviderId(MetadataProvider.Tvdb),
                item.GetProviderId(MetadataProvider.Tmdb)));
        }

        return results.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

}
