using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Dexter;

/// <summary>
/// Manages the dedicated Jellyfin library and storage directories for synced dexter.pw streams.
/// </summary>
public sealed class DexterLibraryService(
    ILibraryManager libraryManager,
    ILogger<DexterLibraryService> logger)
{
    public async Task<(string MoviesRoot, string TvRoot)> EnsureDedicatedLibraryAsync(
        StreamingConfiguration config,
        CancellationToken cancellationToken)
    {
        var libraryName = string.IsNullOrWhiteSpace(config.DexterLibraryName)
            ? "Dexter"
            : config.DexterLibraryName.Trim();
        var basePath = string.IsNullOrWhiteSpace(config.DexterStoragePath)
            ? "/data/streams/dexter"
            : config.DexterStoragePath.Trim();

        var moviesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(basePath, "movies")));
        var tvRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(basePath, "tv")));
        Directory.CreateDirectory(moviesRoot);
        Directory.CreateDirectory(tvRoot);

        var folders = libraryManager.GetVirtualFolders() ?? new List<VirtualFolderInfo>();
        var existing = folders.FirstOrDefault(v => string.Equals(v.Name, libraryName, StringComparison.OrdinalIgnoreCase));

        if (config.DexterIntegrateIntoMainLibraries)
        {
            if (existing is not null)
            {
                await libraryManager.RemoveVirtualFolder(existing.Name, refreshLibrary: false).ConfigureAwait(false);
                logger.LogInformation("Removed dedicated Dexter library '{Library}' because DexterIntegrateIntoMainLibraries is enabled.", existing.Name);
            }

            AttachToPrimaryLibraries(folders, moviesRoot, tvRoot);
            cancellationToken.ThrowIfCancellationRequested();
            return (moviesRoot, tvRoot);
        }

        if (existing is null)
        {
            var options = new LibraryOptions
            {
                PathInfos = new[]
                {
                    new MediaPathInfo(moviesRoot),
                    new MediaPathInfo(tvRoot)
                },
                EnablePhotos = false,
                EnableRealtimeMonitor = false,
                SaveLocalMetadata = true
            };

            await libraryManager.AddVirtualFolder(libraryName, collectionType: null, options, refreshLibrary: false)
                .ConfigureAwait(false);
            logger.LogInformation("Created dedicated Dexter library '{Library}' ({Movies}, {Tv})", libraryName, moviesRoot, tvRoot);
        }
        else
        {
            var locations = existing.Locations ?? Array.Empty<string>();
            foreach (var target in new[] { moviesRoot, tvRoot })
            {
                var hasPath = locations.Any(loc =>
                    !string.IsNullOrWhiteSpace(loc) &&
                    string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(loc)), target, StringComparison.OrdinalIgnoreCase));
                if (!hasPath)
                {
                    libraryManager.AddMediaPath(existing.Name, new MediaPathInfo(target));
                    logger.LogInformation("Added storage path {Path} to Dexter library '{Library}'", target, existing.Name);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (moviesRoot, tvRoot);
    }

    private void AttachToPrimaryLibraries(IReadOnlyList<VirtualFolderInfo> folders, string moviesRoot, string tvRoot)
    {
        AttachRootToFirstLibrary(folders, "movies", moviesRoot);
        AttachRootToFirstLibrary(folders, "tvshows", tvRoot);
    }

    private void AttachRootToFirstLibrary(IReadOnlyList<VirtualFolderInfo> folders, string collectionType, string targetRoot)
    {
        var candidates = folders.Where(v =>
            string.Equals(v.CollectionType?.ToString(), collectionType, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(v.Name) &&
            !(v.Locations ?? Array.Empty<string>()).All(l => l.Contains("/emby/", StringComparison.OrdinalIgnoreCase) || l.Contains("mediathek", StringComparison.OrdinalIgnoreCase)));

        var primary = candidates.FirstOrDefault(v =>
            !(v.Name!.Contains('(', StringComparison.Ordinal))) ?? candidates.FirstOrDefault();

        if (primary is null)
        {
            return;
        }

        var locations = primary.Locations ?? Array.Empty<string>();
        var alreadyAdded = locations.Any(loc =>
            !string.IsNullOrWhiteSpace(loc) &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(loc)), targetRoot, StringComparison.OrdinalIgnoreCase));
        if (!alreadyAdded)
        {
            libraryManager.AddMediaPath(primary.Name, new MediaPathInfo(targetRoot));
            logger.LogInformation("Integrated Dexter {Type} path {Path} into primary library '{Library}'", collectionType, targetRoot, primary.Name);
        }
    }

    internal static int CountProvisionedStrmOnDisk(StreamingConfiguration config, int? tmdbId, string? mediaType)
    {
        if (!tmdbId.HasValue || tmdbId.Value <= 0)
        {
            return 0;
        }

        var basePath = string.IsNullOrWhiteSpace(config.DexterStoragePath)
            ? "/data/streams/dexter"
            : config.DexterStoragePath.Trim();
        var subDirs = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase)
            ? new[] { "movies" }
            : string.Equals(mediaType, "tv", StringComparison.OrdinalIgnoreCase)
                ? new[] { "tv" }
                : new[] { "movies", "tv" };
        var marker = $"[tmdbid-{tmdbId.Value}]";
        var count = 0;

        foreach (var sub in subDirs)
        {
            var root = Path.Combine(basePath, sub);
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    if (!Path.GetFileName(dir).Contains(marker, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    count += Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories).Count();
                }
            }
            catch (IOException)
            {
                // Ignore transient mount errors while checking provisioning state.
            }
        }

        return count;
    }
}
