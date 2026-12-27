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
        var localCleanup = LocalDuplicateQuarantineHelper.Run(localTvRoots, localMovieRoots, "/data/.quarantine/duplicates", _logger);
        removed += localCleanup.RemovedMediathekDuplicates;
        var rewrittenLoopback = RewriteHairpinLoopbackStrms(
            localTvRoots.Concat(roots).Concat(new[] { "/data/emby/profiles" }),
            config.PublicServerUrl,
            _logger);
        var unlocked = Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(localTvRoots, _logger);

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;

            foreach (var dir in Directory.GetDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var folderName = Path.GetFileName(dir);
                if (PreservedFanEditFolders.Contains(folderName) ||
                    SeerrRequestGuard.IsSubscribedFolder(folderName, config.ConsumetSubscribedShows))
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

        _logger.LogInformation(
            "Pruned {Count} dynamic AnimeKai/Dexter .strm/.nfo files (Fan-Edits preserved), unlocked {Unlocked} NFOs, quarantined {Q} duplicate local videos, rewrote {Loop} hairpin loopback STRMs",
            removed, unlocked, localCleanup.QuarantinedVideos, rewrittenLoopback);
        if (removed > 0 || unlocked > 0 || localCleanup.QuarantinedVideos > 0 || rewrittenLoopback > 0)
        {
            await AnimeSyncService.QueueTargetedRefreshAsync(_libraryManager, _directoryService, _logger, roots.Concat(localTvRoots), cancellationToken).ConfigureAwait(false);
        }

        progress.Report(100);
    }

    private static readonly System.Text.RegularExpressions.Regex SeasonEpRx = new(@"S(\d{1,3})E(\d{1,4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex JunkRecapFolderRx = new(@"\b(?:play\s*back|recap|digest|pv|trailer)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Rewrites external hairpin STRM URLs (e.g. https://public.host/AnimeKai/...) to http://127.0.0.1:8096/...
    /// so Jellyfin's server-side FFmpeg never times out routing back through Cloudflare/reverse proxy.
    /// </summary>
    internal static int RewriteHairpinLoopbackStrms(IEnumerable<string> roots, string? publicServerUrl, ILogger logger)
    {
        var publicHost = Uri.TryCreate(publicServerUrl, UriKind.Absolute, out var pubUri) ? pubUri.Host : string.Empty;
        var rewritten = 0;

        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            IEnumerable<string> strms;
            try
            {
                strms = Directory.EnumerateFiles(root, "*.strm", SearchOption.AllDirectories).ToList();
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var strm in strms)
            {
                try
                {
                    var url = File.ReadAllText(strm).Trim();
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) continue;
                    var isLocalRoute = uri.AbsolutePath.StartsWith("/AnimeKai/", StringComparison.OrdinalIgnoreCase) ||
                                       uri.AbsolutePath.StartsWith("/StreamHub/", StringComparison.OrdinalIgnoreCase);
                    if (!isLocalRoute) continue;
                    if (uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                        uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(publicHost) && !uri.Host.Equals(publicHost, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var localUrl = $"http://127.0.0.1:8096{uri.PathAndQuery}";
                    File.WriteAllText(strm, localUrl + "\n");
                    rewritten++;
                }
                catch (IOException ex)
                {
                    logger.LogDebug(ex, "Could not rewrite hairpin STRM {Path}", strm);
                }
            }
        }

        if (rewritten > 0)
        {
            logger.LogInformation("Rewrote {Count} hairpin loopback .strm URL(s) to http://127.0.0.1:8096.", rewritten);
        }

        return rewritten;
    }

    internal static int PruneStrmsCoveredByLocalVideos(IEnumerable<string> strmRoots, IEnumerable<string> localRoots, ILogger logger)
    {
        var videoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm" };
        var localSeries = new Dictionary<string, (string Dir, HashSet<(int Season, int Episode)> RealEps)>(StringComparer.OrdinalIgnoreCase);

        foreach (var lRoot in localRoots)
        {
            if (!Directory.Exists(lRoot)) continue;
            foreach (var dir in Directory.GetDirectories(lRoot))
            {
                var realFiles = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Where(f => videoExts.Contains(Path.GetExtension(f)))
                    .ToList();
                if (realFiles.Count == 0) continue;

                var key = NormalizeTitleKey(Path.GetFileName(dir));
                if (string.IsNullOrWhiteSpace(key)) continue;

                var epSet = new HashSet<(int, int)>();
                foreach (var f in realFiles)
                {
                    var m = SeasonEpRx.Match(Path.GetFileNameWithoutExtension(f));
                    if (m.Success)
                    {
                        epSet.Add((int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
                    }
                }

                if (!localSeries.ContainsKey(key)) localSeries[key] = (dir, epSet);
                else localSeries[key].RealEps.UnionWith(epSet);
            }
        }

        var removed = 0;
        foreach (var sRoot in strmRoots)
        {
            if (!Directory.Exists(sRoot)) continue;
            foreach (var dir in Directory.GetDirectories(sRoot))
            {
                var folderName = Path.GetFileName(dir);
                if (PreservedFanEditFolders.Contains(folderName)) continue;
                var hasRealVideo = false;
                var strms = new List<string>();
                foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(file);
                    if (videoExts.Contains(ext))
                    {
                        hasRealVideo = true;
                        break;
                    }

                    if (ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Path.GetFileName(file), "trailer.strm", StringComparison.OrdinalIgnoreCase))
                    {
                        strms.Add(file);
                    }
                }

                if (hasRealVideo) continue;

                if (JunkRecapFolderRx.IsMatch(folderName))
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        removed += strms.Count;
                        logger.LogInformation("Pruned junk recap/playback STRM folder '{Dir}'.", dir);
                    }
                    catch (IOException ex) { logger.LogDebug(ex, "Could not delete junk recap folder {Dir}", dir); }
                    continue;
                }

                var key = NormalizeTitleKey(folderName);
                if (!localSeries.TryGetValue(key, out var localInfo)) continue;

                if (localInfo.RealEps.Count == 0)
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        removed += strms.Count;
                        logger.LogInformation("Pruned duplicate STRM movie '{Dir}' covered by local real video.", dir);
                    }
                    catch (IOException ex) { logger.LogDebug(ex, "Could not delete duplicate STRM movie dir {Dir}", dir); }
                    continue;
                }

                foreach (var strm in strms)
                {
                    var m = SeasonEpRx.Match(Path.GetFileNameWithoutExtension(strm));
                    if (!m.Success) continue;

                    var epKey = (Season: int.Parse(m.Groups[1].Value), Episode: int.Parse(m.Groups[2].Value));
                    if (localInfo.RealEps.Contains(epKey))
                    {
                        try
                        {
                            File.Delete(strm);
                            var nfo = Path.ChangeExtension(strm, ".nfo");
                            if (File.Exists(nfo)) File.Delete(nfo);
                            removed++;
                        }
                        catch (IOException ex) { logger.LogDebug(ex, "Could not delete covered episode STRM {Path}", strm); }
                    }
                    else
                    {
                        try
                        {
                            var destSeason = Path.Combine(localInfo.Dir, $"Season {epKey.Season:D2}");
                            Directory.CreateDirectory(destSeason);
                            var destStrm = Path.Combine(destSeason, Path.GetFileName(strm));
                            if (!File.Exists(destStrm))
                            {
                                File.Move(strm, destStrm, overwrite: false);
                                var srcNfo = Path.ChangeExtension(strm, ".nfo");
                                var destNfo = Path.ChangeExtension(destStrm, ".nfo");
                                if (File.Exists(srcNfo) && !File.Exists(destNfo)) File.Move(srcNfo, destNfo, overwrite: false);
                                logger.LogInformation("Merged missing episode S{S:D2}E{E:D2} STRM into local series '{Dir}'.", epKey.Season, epKey.Episode, localInfo.Dir);
                            }
                            else
                            {
                                File.Delete(strm);
                                var nfo = Path.ChangeExtension(strm, ".nfo");
                                if (File.Exists(nfo)) File.Delete(nfo);
                                removed++;
                            }
                        }
                        catch (IOException ex) { logger.LogDebug(ex, "Could not merge episode STRM {Path}", strm); }
                    }
                }

                var remaining = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories)
                    .Any(f => !string.Equals(Path.GetFileName(f), "trailer.strm", StringComparison.OrdinalIgnoreCase));
                if (!remaining)
                {
                    try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
                }
            }
        }

        return removed;
    }

    private static string NormalizeTitleKey(string rawName)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(rawName, @"\s*\[[^\]]+\]", string.Empty);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(?:\s*\(\d{4}\))+\s*$", string.Empty);
        return System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
    }
}
