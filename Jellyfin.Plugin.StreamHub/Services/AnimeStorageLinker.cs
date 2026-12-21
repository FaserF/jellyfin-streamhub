using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Universal storage, symlink, and NFO serialization helper for anime fan-edits and recuts.
/// </summary>
internal static partial class AnimeStorageLinker
{
    private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    internal static string ResolveTvStorageRoot(string storageRoot)
        => Path.Combine(storageRoot, "tv");

    internal static string ResolveMoviesStorageRoot(string storageRoot)
        => Path.Combine(storageRoot, "movies");

    internal static bool EnsureStoragePathInLibrary(
        ILibraryManager libraryManager,
        string storageRoot,
        ILogger logger)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(storageRoot))
            {
                return false;
            }

            var tvRoot = ResolveTvStorageRoot(storageRoot);
            var moviesRoot = ResolveMoviesStorageRoot(storageRoot);
            Directory.CreateDirectory(tvRoot);
            Directory.CreateDirectory(moviesRoot);

            var virtualFolders = libraryManager.GetVirtualFolders() ?? new List<VirtualFolderInfo>();
            var tvOk = EnsureFolderPathRegistered(libraryManager, virtualFolders, tvRoot, "tvshows", new[] { "Serien", "TV Shows", "Anime" }, logger, legacyPathToRemove: storageRoot);
            var moviesOk = EnsureFolderPathRegistered(libraryManager, virtualFolders, moviesRoot, "movies", new[] { "Filme", "Movies", "Anime Movies" }, logger);
            return tvOk || moviesOk;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not auto-register storage paths under {Path} into Jellyfin libraries", storageRoot);
            return false;
        }
    }

    private static bool EnsureFolderPathRegistered(
        ILibraryManager libraryManager,
        IReadOnlyList<VirtualFolderInfo> virtualFolders,
        string targetPath,
        string collectionType,
        string[] preferredNames,
        ILogger logger,
        string? legacyPathToRemove = null)
    {
        var folder = preferredNames
            .Select(name => virtualFolders.FirstOrDefault(v =>
                string.Equals(v.CollectionType?.ToString(), collectionType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(v => v != null)
            ?? virtualFolders.FirstOrDefault(v =>
                string.Equals(v.CollectionType?.ToString(), collectionType, StringComparison.OrdinalIgnoreCase));

        if (folder == null)
        {
            logger.LogWarning("No '{CollectionType}' library found to auto-register anime storage path {Path}", collectionType, targetPath);
            return false;
        }

        var normalizedTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath));
        var locations = folder.Locations ?? Array.Empty<string>();
        var exists = locations.Any(loc =>
            !string.IsNullOrWhiteSpace(loc) &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(loc)), normalizedTarget, StringComparison.OrdinalIgnoreCase));

        if (!exists)
        {
            libraryManager.AddMediaPath(folder.Name, new MediaBrowser.Model.Configuration.MediaPathInfo
            {
                Path = targetPath
            });
            logger.LogInformation("Auto-registered dedicated anime storage path {Path} into {CollectionType} library '{Library}'", targetPath, collectionType, folder.Name);
        }

        if (!string.IsNullOrWhiteSpace(legacyPathToRemove))
        {
            var normalizedLegacy = Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyPathToRemove));
            var legacyMatch = locations.FirstOrDefault(loc =>
                !string.IsNullOrWhiteSpace(loc) &&
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(loc)), normalizedLegacy, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(legacyMatch))
            {
                libraryManager.RemoveMediaPath(folder.Name, legacyMatch);
                logger.LogInformation("Removed legacy flat AnimeKai path {LegacyPath} from '{Library}' after tv/movies split", legacyMatch, folder.Name);
            }
        }

        return true;
    }

    internal static void CleanupLegacyTargetSymlinks(
        ILibraryManager libraryManager,
        string storageRoot,
        ILogger logger)
    {
        try
        {
            var virtualFolders = libraryManager.GetVirtualFolders() ?? new List<VirtualFolderInfo>();
            var normalizedStorage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageRoot));
            var normalizedTvRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ResolveTvStorageRoot(storageRoot)));
            var normalizedMoviesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ResolveMoviesStorageRoot(storageRoot)));

            foreach (var vf in virtualFolders.Where(v => string.Equals(v.CollectionType?.ToString(), "tvshows", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var loc in vf.Locations ?? Array.Empty<string>())
                {
                    if (string.IsNullOrWhiteSpace(loc) || !Directory.Exists(loc)) continue;
                    var normalizedLoc = Path.TrimEndingDirectorySeparator(Path.GetFullPath(loc));
                    if (string.Equals(normalizedLoc, normalizedStorage, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedLoc, normalizedTvRoot, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedLoc, normalizedMoviesRoot, StringComparison.OrdinalIgnoreCase) ||
                        normalizedLoc.StartsWith(normalizedStorage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Clean Re:Zero Season 00 symlink from other library locations
                    try
                    {
                        var rezeroDirs = Directory.GetDirectories(loc, "*Re*ZERO*", SearchOption.TopDirectoryOnly);
                        foreach (var rDir in rezeroDirs)
                        {
                            var s00 = Path.Combine(rDir, "Season 00");
                            if (Directory.Exists(s00))
                            {
                                var dirInfo = new DirectoryInfo(s00);
                                if (dirInfo.LinkTarget != null || (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                                {
                                    Directory.Delete(s00, recursive: false);
                                    logger.LogInformation("Removed legacy Season 00 symlink from {Path}", s00);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "Could not clean Re:Zero legacy symlink in {Path}", loc);
                    }

                    // Clean standalone show folders in other locations if they contain symlinks
                    var fanEditNames = new[] { "Naruto Kai", "Bleach Kai", "One Pace" };
                    foreach (var showName in fanEditNames)
                    {
                        try
                        {
                            var candidate = Path.Combine(loc, showName);
                            if (Directory.Exists(candidate))
                            {
                                var dirInfo = new DirectoryInfo(candidate);
                                if (dirInfo.LinkTarget != null || (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                                {
                                    Directory.Delete(candidate, recursive: false);
                                    logger.LogInformation("Removed legacy show symlink {Path}", candidate);
                                }
                                else
                                {
                                    var subEntries = Directory.GetFileSystemEntries(candidate);
                                    var hasRealMedia = subEntries.Any(e => e.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) || e.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
                                    if (!hasRealMedia)
                                    {
                                        Directory.Delete(candidate, recursive: true);
                                        logger.LogInformation("Removed legacy symlink show folder {Path}", candidate);
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            logger.LogDebug(ex, "Could not clean legacy show folder {Show} in {Path}", showName, loc);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Legacy symlink cleanup completed with non-fatal notice.");
        }
    }

    internal static string? ResolveTargetTvLibraryRoot(
        PluginConfiguration config,
        ILibraryManager libraryManager,
        string? providerOverridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(providerOverridePath) && Directory.Exists(providerOverridePath))
            return providerOverridePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrWhiteSpace(config.DefaultTargetLibraryPath) && Directory.Exists(config.DefaultTargetLibraryPath))
            return config.DefaultTargetLibraryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var virtualFolders = libraryManager.GetVirtualFolders() ?? new List<VirtualFolderInfo>();
        var candidates = new List<(string Path, int Score)>();

        foreach (var vf in virtualFolders.Where(v => string.Equals(v.CollectionType?.ToString(), "tvshows", StringComparison.OrdinalIgnoreCase)))
        {
            var vfName = vf.Name ?? string.Empty;
            foreach (var loc in (vf.Locations ?? Array.Empty<string>()).Where(l => !string.IsNullOrWhiteSpace(l) && Directory.Exists(l)))
            {
                var score = string.Equals(loc, "/data/tv", StringComparison.OrdinalIgnoreCase) ? 100 : 0;
                if (string.Equals(vfName, "Serien", StringComparison.OrdinalIgnoreCase) || string.Equals(vfName, "TV Shows", StringComparison.OrdinalIgnoreCase) || string.Equals(vfName, "Anime", StringComparison.OrdinalIgnoreCase))
                    score += 50;
                if (loc.Contains("emby", StringComparison.OrdinalIgnoreCase) || vfName.Contains("emby", StringComparison.OrdinalIgnoreCase) || loc.Contains("mediathek", StringComparison.OrdinalIgnoreCase) || loc.Contains("youtube", StringComparison.OrdinalIgnoreCase))
                    score -= 80;
                try { if (Directory.GetDirectories(loc, "*Re*ZERO*", SearchOption.TopDirectoryOnly).Length > 0) score += 40; } catch { }
                candidates.Add((loc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), score));
            }
        }

        return candidates.OrderByDescending(c => c.Score).Select(c => c.Path).FirstOrDefault();
    }

    internal static string ResolveShowDirectory(
        PluginConfiguration config,
        ILibraryManager libraryManager,
        string showFolderName,
        string? providerOverridePath,
        string storageRoot,
        string physicalSubfolder)
    {
        if (!string.IsNullOrWhiteSpace(providerOverridePath) && Directory.Exists(providerOverridePath))
        {
            var trimmed = providerOverridePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.EndsWith(showFolderName, StringComparison.OrdinalIgnoreCase) ? trimmed : Path.Combine(trimmed, showFolderName);
        }

        return Path.Combine(ResolveTvStorageRoot(storageRoot), showFolderName);
    }

    internal static (string WriteDir, string? PerFileSymlinkDir) EnsureStorageLayout(
        string targetDir,
        string physicalDir,
        bool useSymlink,
        ILogger logger)
    {
        Directory.CreateDirectory(targetDir);
        return (targetDir, null);
    }

    internal static void EnsureFileSymlink(string linkPath, string targetFilePath, ILogger logger)
    {
        try
        {
            if (File.Exists(linkPath) || Directory.Exists(linkPath))
            {
                var linkInfo = new FileInfo(linkPath);
                if (linkInfo.LinkTarget != null)
                {
                    var linkParent = Path.GetDirectoryName(linkPath) ?? string.Empty;
                    var resolvedExisting = Path.TrimEndingDirectorySeparator(Path.GetFullPath(linkInfo.LinkTarget, linkParent));
                    var normalizedTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFilePath));
                    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (string.Equals(resolvedExisting, normalizedTarget, comparison))
                    {
                        return;
                    }

                    File.Delete(linkPath);
                }
                else
                {
                    return;
                }
            }

            var linkParentDir = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(linkParentDir))
            {
                Directory.CreateDirectory(linkParentDir);
            }

            File.CreateSymbolicLink(linkPath, targetFilePath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not create file symlink {Link} -> {Target}", linkPath, targetFilePath);
        }
    }

    internal static async Task<bool> WriteIfChangedAsync(string filePath, string newContent, CancellationToken cancellationToken)
    {
        if (File.Exists(filePath))
        {
            try
            {
                var existing = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                if (string.Equals(existing.Trim(), newContent.Trim(), StringComparison.Ordinal))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                // In case of read collision, overwrite
            }
        }

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllTextAsync(filePath, newContent, Utf8WithoutBom, cancellationToken).ConfigureAwait(false);
        return true;
    }

}
