using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Manual cleanup task that removes dynamic Consumet &amp; Movies/TV .strm/.nfo files
/// while explicitly preserving static Fan-Edit directories (ReZero, One Pace, Naruto Kai, Bleach Kai).
/// </summary>
public sealed class PruneDynamicAnimeStrmTask : IScheduledTask
{
    private static readonly HashSet<string> PreservedFanEditFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "ReZero",
        "ReZero - The Perfect Run",
        "Re:Zero - The Perfect Run",
        "One Pace",
        "Naruto Kai",
        "Bleach Kai"
    };

    private readonly ILibraryManager _libraryManager;
    private readonly IDirectoryService? _directoryService;
    private readonly ILogger<PruneDynamicAnimeStrmTask> _logger;

    public PruneDynamicAnimeStrmTask(ILibraryManager libraryManager, ILogger<PruneDynamicAnimeStrmTask> logger, IDirectoryService? directoryService = null)
    {
        _libraryManager = libraryManager;
        _logger = logger;
        _directoryService = directoryService;
    }

    public string Name => "Prune Dynamic AnimeKai .strm Catalogs (Preserve Fan-Edits)";
    public string Key => "PruneDynamicAnimeStrmTask";
    public string Description => "Deletes dynamic Consumet and Movies/TV .strm/.nfo files while keeping Re:Zero, One Pace, Naruto Kai, and Bleach Kai intact.";
    public string Category => "StreamHub";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(10);
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var removed = 0;

        var roots = new[]
        {
            !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? Path.Combine(config.DedicatedStoragePath.Trim(), "tv") : "/data/animekai/tv",
            !string.IsNullOrWhiteSpace(config.MoviesStoragePath) ? config.MoviesStoragePath.Trim() : "/data/streams/movies",
            !string.IsNullOrWhiteSpace(config.TvStoragePath) ? config.TvStoragePath.Trim() : "/data/streams/tv",
            "/data/streams/dexter/tv"
        };

        var localTvRoots = new[] { "/data/merged/tv", "/data/tv" };
        var localMovieRoots = new[] { "/data/merged/movies", "/data/movies" };
        var movieStrmRoots = new[]
        {
            !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? Path.Combine(config.DedicatedStoragePath.Trim(), "movies") : "/data/animekai/movies",
            !string.IsNullOrWhiteSpace(config.MoviesStoragePath) ? config.MoviesStoragePath.Trim() : "/data/streams/movies",
            "/data/streams/dexter/movies"
        };
        removed += PruneStrmsCoveredByLocalVideos(roots, localTvRoots, _logger);
        removed += PruneStrmsCoveredByLocalVideos(movieStrmRoots, localMovieRoots, _logger);
        removed += Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.CollapseMediathekStreamDuplicates(localTvRoots, _logger);
        var unlocked = Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localTvRoots, _logger);

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;

            foreach (var dir in Directory.GetDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var folderName = Path.GetFileName(dir);
                if (PreservedFanEditFolders.Contains(folderName))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) ||
                        file.EndsWith(".nfo", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(file);
                        removed++;
                    }
                }
            }
        }

        _logger.LogInformation("Pruned {Count} dynamic AnimeKai/Dexter .strm/.nfo files (Fan-Edits preserved) and unlocked {Unlocked} NFOs", removed, unlocked);
        if (removed > 0 || unlocked > 0)
        {
            await AnimeSyncService.QueueTargetedRefreshAsync(_libraryManager, _directoryService, _logger, roots, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(100);
    }

    /// <summary>
    /// Removes duplicate .strm/.nfo files inside STRM roots (e.g. /data/streams/dexter/tv) whenever a local real video series covers the same normalized title.
    /// </summary>
    internal static int PruneStrmsCoveredByLocalVideos(IEnumerable<string> strmRoots, IEnumerable<string> localTvRoots, ILogger logger)
    {
        var videoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm" };
        var localSeries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var lRoot in localTvRoots)
        {
            if (!Directory.Exists(lRoot)) continue;
            foreach (var dir in Directory.GetDirectories(lRoot))
            {
                var hasRealVideo = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Any(f => videoExts.Contains(Path.GetExtension(f)));
                if (hasRealVideo)
                {
                    var key = NormalizeTitleKey(Path.GetFileName(dir));
                    if (!string.IsNullOrWhiteSpace(key)) localSeries.Add(key);
                }
            }
        }

        if (localSeries.Count == 0) return 0;

        var removed = 0;
        foreach (var sRoot in strmRoots)
        {
            if (!Directory.Exists(sRoot)) continue;
            foreach (var dir in Directory.GetDirectories(sRoot))
            {
                var folderName = Path.GetFileName(dir);
                if (PreservedFanEditFolders.Contains(folderName)) continue;

                var key = NormalizeTitleKey(folderName);
                if (!localSeries.Contains(key)) continue;

                var hasRealVideo = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Any(f => videoExts.Contains(Path.GetExtension(f)));
                if (hasRealVideo) continue;

                try
                {
                    var files = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories).ToList();
                    Directory.Delete(dir, recursive: true);
                    removed += files.Count;
                    logger.LogInformation("Pruned duplicate STRM series '{Dir}' covered by local real video library.", dir);
                }
                catch (IOException ex)
                {
                    logger.LogDebug(ex, "Could not delete duplicate STRM series dir {Dir}", dir);
                }
            }
        }

        return removed;
    }

    private static string NormalizeTitleKey(string rawName)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(rawName, @"\s*\[[^\]]+\]", string.Empty);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(?:\s*\(\d{4}\))+\s*$", string.Empty);
        s = System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
        return s;
    }
}
