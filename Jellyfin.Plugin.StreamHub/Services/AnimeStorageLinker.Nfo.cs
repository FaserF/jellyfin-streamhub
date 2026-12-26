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

internal static partial class AnimeStorageLinker
{
    internal static async Task DownloadArtworkAsync(
        System.Net.Http.HttpClient httpClient,
        string imageUrl,
        string destinationPath,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (File.Exists(destinationPath))
        {
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var response = await httpClient.GetAsync(imageUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Artwork download from {Url} failed with status {StatusCode}", imageUrl, response.StatusCode);
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            await stream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Successfully downloaded artwork to {Path}", destinationPath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to download artwork from {Url} to {Path}", imageUrl, destinationPath);
        }
    }

    internal static void TryDeleteOppositeStrm(string physicalDir, string? symlinkDir, string fileNameBase)
    {
        var physicalStrm = Path.Combine(physicalDir, $"{fileNameBase}.strm");
        if (File.Exists(physicalStrm))
        {
            try { File.Delete(physicalStrm); } catch (IOException) { /* busy or locked */ }
        }

        if (!string.IsNullOrWhiteSpace(symlinkDir))
        {
            var symlinkStrm = Path.Combine(symlinkDir, $"{fileNameBase}.strm");
            if (File.Exists(symlinkStrm))
            {
                try { File.Delete(symlinkStrm); } catch (IOException) { /* busy or locked */ }
            }
        }
    }

    internal static string BuildTvShowNfo(
        string title,
        string plot,
        string? originalTitle = null,
        IEnumerable<string>? genres = null,
        string? studio = null,
        string? posterUrl = null,
        string? tvdbId = null,
        string? imdbId = null,
        double? imdbRating = null,
        string? tmdbId = null,
        int? year = null) =>
        AnimeNfoBuilder.BuildTvShowNfo(title, plot, originalTitle, genres, studio, posterUrl, tvdbId, imdbId, imdbRating, tmdbId, year);

    internal static string BuildEpisodeNfo(
        string title,
        string showTitle,
        int seasonNumber,
        int episodeNumber,
        string? plot,
        string? thumbUrl,
        string lang = "jpn",
        bool hasSubtitles = true,
        int? introStart = null,
        int? introEnd = null,
        int? outroStart = null,
        int? outroEnd = null,
        string? mangaChapters = null,
        double? rating = null,
        string? aired = null) =>
        AnimeNfoBuilder.BuildEpisodeNfo(title, showTitle, seasonNumber, episodeNumber, plot, thumbUrl, lang, hasSubtitles, introStart, introEnd, outroStart, outroEnd, mangaChapters, rating, aired);

    internal static string BuildMovieNfo(
        string title,
        string plot,
        string? originalTitle = null,
        IEnumerable<string>? genres = null,
        string? studio = null,
        string? posterUrl = null,
        string? imdbId = null,
        double? imdbRating = null,
        string? tmdbId = null,
        int? year = null,
        int? runtimeMinutes = null) =>
        AnimeNfoBuilder.BuildMovieNfo(title, plot, originalTitle, genres, studio, posterUrl, imdbId, imdbRating, tmdbId, year, runtimeMinutes);

    internal static string BuildSeasonNfo(string title, int seasonNumber, string? plot = null, bool lockData = false) =>
        AnimeNfoBuilder.BuildSeasonNfo(title, seasonNumber, plot, lockData);

    internal static async Task SanitizeSpecialsPlacementAsync(
        ILibraryManager libraryManager,
        string targetSeasonDir,
        string physicalSeasonDir,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            var items = libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true
            });

            if (items == null || items.Count == 0)
            {
                return;
            }

            var cleaned = 0;
            foreach (var baseItem in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (baseItem is not Episode ep || string.IsNullOrWhiteSpace(ep.Path))
                {
                    continue;
                }

                var isTargetSpecial = ep.Path.StartsWith(targetSeasonDir, StringComparison.OrdinalIgnoreCase) ||
                                      ep.Path.StartsWith(physicalSeasonDir, StringComparison.OrdinalIgnoreCase) ||
                                      (ep.ParentIndexNumber == 0 && ep.Path.Contains("[Arc ", StringComparison.OrdinalIgnoreCase));

                if (!isTargetSpecial)
                {
                    continue;
                }

                string? desiredTitle = null;
                var nfoPath = Path.ChangeExtension(ep.Path, ".nfo");
                if (File.Exists(nfoPath))
                {
                    try
                    {
                        var doc = XDocument.Load(nfoPath);
                        desiredTitle = doc.Root?.Element("title")?.Value;
                    }
                    catch
                    {
                        // Ignore malformed NFO
                    }
                }

                var titleChanged = !string.IsNullOrWhiteSpace(desiredTitle) &&
                                   !string.Equals(ep.Name, desiredTitle, StringComparison.Ordinal);

                var isFanEdit = Jellyfin.Plugin.StreamHub.Providers.AnimeKaiNfoReader.IsFanEditPath(ep.Path);
                var shouldLock = LockPolicyHelper.ShouldLockItem(
                    isFanEdit,
                    hasValidTitle: !string.IsNullOrWhiteSpace(desiredTitle ?? ep.Name),
                    hasValidPlot: AnimeNfoBuilder.IsValidPlot(ep.Overview),
                    isEpisode: true,
                    seasonNumber: ep.ParentIndexNumber,
                    episodeNumber: ep.IndexNumber);

                if (titleChanged ||
                    ep.AirsBeforeSeasonNumber.HasValue ||
                    ep.AirsAfterSeasonNumber.HasValue ||
                    ep.AirsBeforeEpisodeNumber.HasValue ||
                    ep.IsLocked != shouldLock ||
                    (ep.ProviderIds != null && ep.ProviderIds.Count > 0))
                {
                    if (!string.IsNullOrWhiteSpace(desiredTitle))
                    {
                        ep.Name = desiredTitle;
                        ep.SortName = null;
                    }

                    ep.AirsBeforeSeasonNumber = null;
                    ep.AirsAfterSeasonNumber = null;
                    ep.AirsBeforeEpisodeNumber = null;
                    ep.OriginalTitle = ep.Name;
                    ep.ProviderIds?.Clear();
                    ep.IsLocked = shouldLock;
                    await libraryManager.UpdateItemAsync(ep, ep.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                    cleaned++;
                }
            }

            if (cleaned > 0)
            {
                logger.LogInformation("Sanitized {Count} Season 00 episodes (removed TVDB mid-season injection flags and locked metadata).", cleaned);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not sanitize Season 00 specials placement in Jellyfin database.");
        }
    }

    internal static void PruneStaleSeasonFiles(
        Dictionary<string, HashSet<string>> syncedBaseNamesByDir,
        ILogger logger)
    {
        foreach (var (dir, validBases) in syncedBaseNamesByDir)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.GetFiles(dir))
            {
                var ext = Path.GetExtension(file);
                if (!ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".nfo", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Equals("season", StringComparison.OrdinalIgnoreCase) || validBases.Contains(name))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Could not remove stale generated file {Path}", file);
                }
            }
        }
    }

    private static bool IsGeneratedPointerOrNfo(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".nfo", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".part", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrNestedPath(string path1, string path2)
    {
        try
        {
            var p1 = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path1));
            var p2 = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path2));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(p1, p2, comparison) ||
                   p1.StartsWith(p2 + Path.DirectorySeparatorChar, comparison) ||
                   p2.StartsWith(p1 + Path.DirectorySeparatorChar, comparison);
        }
        catch
        {
            return false;
        }
    }

}
