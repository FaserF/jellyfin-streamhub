using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Safely quarantines lower-quality duplicate local video files (same movie or same SxxExx episode
/// in the same folder) into /data/.quarantine/duplicates and cleans misleading ' - [Mediathek Stream]' tags
/// on non-Mediathek STRM files.
/// </summary>
internal static class LocalDuplicateQuarantineHelper
{
    private static readonly Regex SeasonEpRegex = new(@"S(\d{1,3})E(\d{1,4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DualAudioRegex = new(@"\b(?:dual(?:[\s._-]*audio)?|ja\+en|de\+en|multi|ger(?:man)?[\s._-]+eng?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RepackRegex = new(@"\b(?:repack|proper|remux|bluray|bd)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ResRegex = new(@"\b(2160|1080|720|480)p\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm"
    };

    private const long DefaultMinFreeDiskBytes = 10L * 1024 * 1024 * 1024;
    private static readonly string[] RemoteOrMergedPrefixes =
    [
        "/data/merged",
        "/data/cloud_pool",
        "/data/telegram"
    ];

    internal sealed record CleanupSummary(int QuarantinedVideos, int StrippedMediathekTags, int RemovedMediathekDuplicates);

    /// <summary>
    /// Returns true if the given path is on a FUSE/mergerfs/cloud mount (or is a symlink resolving to one)
    /// so duplicate quarantine never pulls remote cloud files onto local disk.
    /// </summary>
    internal static bool IsRemoteOrMergedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (StartsWithRemotePrefix(path))
        {
            return true;
        }

        try
        {
            var resolved = ResolveSymlinkTarget(path);
            if (!string.IsNullOrWhiteSpace(resolved) && StartsWithRemotePrefix(resolved))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Keep conservative false if link target cannot be inspected.
        }

        return false;
    }

    private static bool StartsWithRemotePrefix(string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        foreach (var prefix in RemoteOrMergedPrefixes)
        {
            if (normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveSymlinkTarget(string path)
    {
        var info = Directory.Exists(path)
            ? (FileSystemInfo)new DirectoryInfo(path)
            : new FileInfo(path);
        var target = info.ResolveLinkTarget(returnFinalTarget: true);
        if (target is null)
        {
            return null;
        }

        if (Path.IsPathRooted(target.FullName))
        {
            return target.FullName;
        }

        var parent = Path.GetDirectoryName(path) ?? "/";
        return Path.GetFullPath(Path.Combine(parent, target.FullName));
    }

    internal static bool HasSufficientFreeDiskSpace(string path, long minFreeBytes = DefaultMinFreeDiskBytes)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root))
            {
                return true;
            }

            var drive = new DriveInfo(root);
            return drive.AvailableFreeSpace >= minFreeBytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    internal static CleanupSummary Run(
        IEnumerable<string> localTvRoots,
        IEnumerable<string> localMovieRoots,
        string quarantineRoot,
        ILogger logger)
    {
        var qTv = QuarantineDuplicateEpisodes(localTvRoots, quarantineRoot, logger);
        var qMov = QuarantineDuplicateMovies(localMovieRoots, quarantineRoot, logger);
        var (stripped, removed) = NormalizeNonMediathekTags(localTvRoots, logger);

        if (qTv + qMov + stripped + removed > 0)
        {
            logger.LogInformation(
                "LocalDuplicateQuarantineHelper: quarantined {Videos} duplicate local video(s), stripped {Stripped} misleading [Mediathek Stream] tag(s), removed {Removed} duplicate Mediathek STRM(s).",
                qTv + qMov, stripped, removed);
        }

        return new CleanupSummary(qTv + qMov, stripped, removed);
    }

    internal static int ScoreVideoFile(string filePath)
    {
        var name = Path.GetFileNameWithoutExtension(filePath);
        var score = 0;
        if (DualAudioRegex.IsMatch(name)) score += 1000;
        if (RepackRegex.IsMatch(name)) score += 200;

        var res = ResRegex.Match(name);
        if (res.Success && int.TryParse(res.Groups[1].Value, out var height))
        {
            score += height switch
            {
                >= 2160 => 400,
                >= 1080 => 300,
                >= 720 => 150,
                _ => 50
            };
        }

        return score;
    }

    internal static int QuarantineDuplicateEpisodes(IEnumerable<string> tvRoots, string quarantineRoot, ILogger logger)
    {
        var quarantined = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsRemoteOrMergedPath(root))
            {
                logger.LogDebug("LocalDuplicateQuarantineHelper skipping remote/mergerfs TV root: {Root}", root);
                continue;
            }
            foreach (var showDir in SafeGetDirs(root))
            {
                foreach (var seasonDir in SafeGetDirs(showDir))
                {
                    var videos = SafeGetFiles(seasonDir)
                        .Where(f => VideoExtensions.Contains(Path.GetExtension(f)))
                        .Select(f => (Path: f, Match: SeasonEpRegex.Match(Path.GetFileNameWithoutExtension(f))))
                        .Where(x => x.Match.Success)
                        .GroupBy(x => (int.Parse(x.Match.Groups[1].Value), int.Parse(x.Match.Groups[2].Value)));

                    foreach (var group in videos)
                    {
                        var files = group.Select(x => x.Path).ToList();
                        if (files.Count < 2) continue;

                        var ranked = RankVideos(files);
                        foreach (var loser in ranked.Skip(1))
                        {
                            if (MoveToQuarantine(loser, root, quarantineRoot, logger))
                            {
                                quarantined++;
                            }
                        }
                    }
                }
            }
        }

        return quarantined;
    }

    internal static int QuarantineDuplicateMovies(IEnumerable<string> movieRoots, string quarantineRoot, ILogger logger)
    {
        var quarantined = 0;
        foreach (var root in movieRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsRemoteOrMergedPath(root))
            {
                logger.LogDebug("LocalDuplicateQuarantineHelper skipping remote/mergerfs movie root: {Root}", root);
                continue;
            }
            foreach (var movieDir in SafeGetDirs(root))
            {
                var videos = SafeGetFiles(movieDir)
                    .Where(f => VideoExtensions.Contains(Path.GetExtension(f)) &&
                                !Path.GetFileNameWithoutExtension(f).EndsWith("-trailer", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (videos.Count < 2) continue;

                var ranked = RankVideos(videos);
                foreach (var loser in ranked.Skip(1))
                {
                    if (MoveToQuarantine(loser, root, quarantineRoot, logger))
                    {
                        quarantined++;
                    }
                }
            }
        }

        return quarantined;
    }

    internal static (int Stripped, int Removed) NormalizeNonMediathekTags(IEnumerable<string> tvRoots, ILogger logger)
    {
        var stripped = 0;
        var removed = 0;
        const string tag = " - [Mediathek Stream]";

        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsRemoteOrMergedPath(root))
            {
                logger.LogDebug("LocalDuplicateQuarantineHelper skipping remote/mergerfs TV root: {Root}", root);
                continue;
            }
            IEnumerable<string> medStrms;
            try
            {
                medStrms = Directory.EnumerateFiles(root, $"*{tag}.strm", SearchOption.AllDirectories).ToList();
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var strm in medStrms)
            {
                string url;
                try
                {
                    url = File.ReadAllText(strm).Trim();
                }
                catch (IOException)
                {
                    continue;
                }

                // Skip real Mediathek URLs.
                if (url.Contains("/Mediathek/", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("ardmediathek", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("zdf.de", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("arte.tv", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("orf.at", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("kika.de", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("3sat.de", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var dir = Path.GetDirectoryName(strm);
                if (string.IsNullOrWhiteSpace(dir)) continue;

                var fileName = Path.GetFileName(strm);
                var cleanName = fileName.Replace($"{tag}.strm", ".strm", StringComparison.OrdinalIgnoreCase);
                var destStrm = Path.Combine(dir, cleanName);

                var m = SeasonEpRegex.Match(fileName);
                var epCovered = File.Exists(destStrm) || (m.Success && HasOtherMediaForEpisode(dir, strm, m.Value));

                try
                {
                    if (epCovered)
                    {
                        DeleteSidecarsAndFile(strm);
                        removed++;
                    }
                    else
                    {
                        File.Move(strm, destStrm, overwrite: false);
                        MoveSidecar(Path.ChangeExtension(strm, ".nfo"), Path.ChangeExtension(destStrm, ".nfo"));
                        MoveSidecar(Path.ChangeExtension(strm, null) + "-thumb.jpg", Path.ChangeExtension(destStrm, null) + "-thumb.jpg");
                        stripped++;
                    }
                }
                catch (IOException ex)
                {
                    logger.LogDebug(ex, "Could not normalize Mediathek tag on {Path}", strm);
                }
            }
        }

        return (stripped, removed);
    }

    private static List<string> RankVideos(List<string> files) =>
        files
            .OrderByDescending(ScoreVideoFile)
            .ThenByDescending(f =>
            {
                try { return new FileInfo(f).Length; }
                catch (IOException) { return 0L; }
            })
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

    internal static bool MoveToQuarantine(
        string videoPath,
        string rootDir,
        string quarantineRoot,
        ILogger logger,
        long minFreeBytes = DefaultMinFreeDiskBytes)
    {
        if (IsRemoteOrMergedPath(rootDir) || IsRemoteOrMergedPath(videoPath))
        {
            logger.LogDebug("Skipping quarantine of remote/mergerfs file: {Path}", videoPath);
            return false;
        }

        if (!HasSufficientFreeDiskSpace(quarantineRoot, minFreeBytes))
        {
            logger.LogWarning(
                "Aborting quarantine of {Path}: free disk space below {MinGb} GB at {QuarantineRoot}.",
                videoPath,
                minFreeBytes / (1024 * 1024 * 1024),
                quarantineRoot);
            return false;
        }

        try
        {
            var rel = Path.GetRelativePath(rootDir, videoPath);
            var dest = Path.Combine(quarantineRoot, rel);
            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            File.Move(videoPath, dest, overwrite: true);
            MoveSidecar(Path.ChangeExtension(videoPath, ".nfo"), Path.ChangeExtension(dest, ".nfo"));
            MoveSidecar(Path.ChangeExtension(videoPath, null) + "-thumb.jpg", Path.ChangeExtension(dest, null) + "-thumb.jpg");
            logger.LogInformation("Quarantined duplicate local video '{Src}' -> '{Dest}'", videoPath, dest);
            return true;
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Failed to quarantine duplicate video {Path}", videoPath);
            return false;
        }
    }

    private static bool HasOtherMediaForEpisode(string dir, string currentStrm, string epTag)
    {
        return SafeGetFiles(dir).Any(f =>
            !string.Equals(f, currentStrm, StringComparison.OrdinalIgnoreCase) &&
            (VideoExtensions.Contains(Path.GetExtension(f)) || string.Equals(Path.GetExtension(f), ".strm", StringComparison.OrdinalIgnoreCase)) &&
            Path.GetFileName(f).Contains(epTag, StringComparison.OrdinalIgnoreCase));
    }

    private static void MoveSidecar(string src, string dest)
    {
        if (File.Exists(src)) File.Move(src, dest, overwrite: true);
    }

    private static void DeleteSidecarsAndFile(string strm)
    {
        if (File.Exists(strm)) File.Delete(strm);
        var nfo = Path.ChangeExtension(strm, ".nfo");
        if (File.Exists(nfo)) File.Delete(nfo);
        var thumb = Path.ChangeExtension(strm, null) + "-thumb.jpg";
        if (File.Exists(thumb)) File.Delete(thumb);
    }

    private static IEnumerable<string> SafeGetDirs(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch (IOException) { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeGetFiles(string path)
    {
        try { return Directory.GetFiles(path); }
        catch (IOException) { return Array.Empty<string>(); }
    }
}
