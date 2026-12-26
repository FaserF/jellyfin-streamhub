using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Universally computes inline Jellyfin season placement (&lt;airsbefore_season&gt;/&lt;airsbefore_episode&gt;/&lt;airsafter_season&gt;)
/// for Season 00 specials and links companion anime movies inline into their parent TV series Season 00.
/// </summary>
internal static partial class AnimeInlineSpecialsLinker
{
    private static readonly Regex EpisodeNumRegex = new(@"S0*(?<s>\d+)E0*(?<e>\d+)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> SkipFanEdits = new(StringComparer.OrdinalIgnoreCase)
    {
        "One Pace", "Naruto Kai", "Bleach Kai"
    };

    internal static async Task SyncAllInlineSpecialsAndMoviesAsync(
        string storageRoot,
        IReadOnlyList<string> tvRoots,
        ILogger logger,
        CancellationToken cancellationToken,
        ILibraryManager? libraryManager = null)
    {
        var allTvRoots = tvRoots
            .Append(AnimeStorageLinker.ResolveTvStorageRoot(storageRoot))
            .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var moviesRoot = AnimeStorageLinker.ResolveMoviesStorageRoot(storageRoot);
        var linkedMovies = 0;
        var placedSpecials = 0;

        // 1. Build parent TV series index once
        var seriesDirs = new List<(string Dir, string NormKey, string CleanName)>();
        foreach (var root in allTvRoots)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    if (SkipFanEdits.Contains(name))
                    {
                        continue;
                    }

                    var clean = CleanTitleKey(name);
                    var norm = NormalizeAlphaNum(clean);
                    if (norm.Length >= 5)
                    {
                        seriesDirs.Add((dir, norm, clean));
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient FUSE errors
            }
        }

        // 2. Link anime movies inline into their parent TV series Season 00
        var movieRoots = new[] { moviesRoot, "/data/movies" }
            .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var mr in movieRoots)
        {
            foreach (var movieDir in Directory.EnumerateDirectories(mr))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await TryLinkMovieToParentSeriesAsync(movieDir, seriesDirs, cancellationToken).ConfigureAwait(false))
                    {
                        linkedMovies++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Could not inline-link movie {MovieDir}", movieDir);
                }
            }
        }

        // 3. Ensure all Season 00 specials have airsbefore_season / airsafter_season placement tags
        foreach (var (dir, _, _) in seriesDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                placedSpecials += PlaceSeasonZeroSpecials(dir);
            }
            catch (IOException)
            {
                // Ignore transient FUSE errors
            }
        }

        // 4. Also link Season 00 episodes directly in Jellyfin's library DB (handles .strm episodes without .nfo files)
        if (libraryManager != null)
        {
            placedSpecials += await SyncLibrarySeasonZeroSpecialsAsync(libraryManager, logger, cancellationToken).ConfigureAwait(false);
        }

        if (linkedMovies > 0 || placedSpecials > 0)
        {
            logger.LogInformation(
                "Inline specials linker: linked {Movies} anime movies and placed {Specials} Season 00 specials inline.",
                linkedMovies,
                placedSpecials);
        }
    }

    internal static int PlaceSeasonZeroSpecials(string seriesDir)
    {
        var s0Dir = Path.Combine(seriesDir, "Season 00");
        if (!Directory.Exists(s0Dir))
        {
            return 0;
        }

        var regular = CollectRegularEpisodeDates(seriesDir);
        var maxRegularSeason = regular.Count > 0
            ? regular.Max(r => r.Season)
            : GetHighestRegularSeason(seriesDir);
        if (regular.Count == 0 && maxRegularSeason <= 0)
        {
            return 0;
        }

        var updated = 0;
        foreach (var nfo in Directory.EnumerateFiles(s0Dir, "*.nfo"))
        {
            if (string.Equals(Path.GetFileName(nfo), "season.nfo", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var doc = XDocument.Load(nfo);
                var root = doc.Root;
                if (root == null) continue;

                var epTitle = (root.Element("title")?.Value ?? string.Empty).Trim();
                var showTitle = (root.Element("showtitle")?.Value ?? string.Empty).Trim();
                var isFanEdit = Path.GetFileName(nfo).Contains("[Arc ", StringComparison.OrdinalIgnoreCase) ||
                                epTitle.Contains("[Arc ", StringComparison.OrdinalIgnoreCase) ||
                                epTitle.Contains("The Perfect Run", StringComparison.OrdinalIgnoreCase) ||
                                showTitle.Contains("The Perfect Run", StringComparison.OrdinalIgnoreCase);

                var existingBefore = root.Element("airsbefore_season");
                var existingBeforeEp = root.Element("airsbefore_episode");
                var existingAfter = root.Element("airsafter_season");
                if (isFanEdit)
                {
                    if (existingBefore != null || existingAfter != null || existingBeforeEp != null)
                    {
                        existingBefore?.Remove();
                        existingBeforeEp?.Remove();
                        existingAfter?.Remove();
                        var lockFan = root.Element("lockdata");
                        if (lockFan != null) lockFan.Value = "false";
                        doc.Save(nfo);
                        updated++;
                    }
                    continue;
                }

                // Preserve explicit airsbefore_season/airsbefore_episode (e.g. from TVDB/story order).
                var curBefore = int.TryParse(existingBefore?.Value.Trim(), out var bv) && bv > 0 ? bv : (int?)null;
                var curBeforeEp = int.TryParse(existingBeforeEp?.Value.Trim(), out var bev) && bev > 0 ? bev : (int?)null;
                var curAfter = int.TryParse(existingAfter?.Value.Trim(), out var av) && av > 0 ? av : (int?)null;
                if (curBefore.HasValue)
                {
                    continue;
                }

                var aired = (root.Element("aired")?.Value ?? string.Empty).Trim();
                if (aired.Length < 10)
                {
                    var yr = (root.Element("year")?.Value ?? string.Empty).Trim();
                    aired = yr.Length == 4 ? $"{yr}-07-01" : string.Empty;
                }
                else
                {
                    aired = aired[..10];
                }

                var (beforeSeason, beforeEp, afterSeason) = ComputeInlinePlacement(aired, regular);
                if (!beforeSeason.HasValue && !afterSeason.HasValue)
                {
                    if (curAfter.HasValue || maxRegularSeason <= 0)
                    {
                        continue;
                    }

                    afterSeason = maxRegularSeason;
                }

                if (curAfter == afterSeason && !beforeSeason.HasValue)
                {
                    continue;
                }

                existingBefore?.Remove();
                existingBeforeEp?.Remove();
                existingAfter?.Remove();

                if (beforeSeason.HasValue && beforeSeason.Value > 0 && beforeEp.HasValue && beforeEp.Value > 0)
                {
                    root.Add(new XElement("airsbefore_season", beforeSeason.Value));
                    root.Add(new XElement("airsbefore_episode", beforeEp.Value));
                }
                else if (afterSeason.HasValue && afterSeason.Value > 0)
                {
                    root.Add(new XElement("airsafter_season", afterSeason.Value));
                }
                else
                {
                    continue;
                }

                var lockEl = root.Element("lockdata");
                if (lockEl != null)
                {
                    lockEl.Value = "false";
                }

                doc.Save(nfo);
                updated++;
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException)
            {
                // Ignore malformed or unwritable NFO
            }
        }

        return updated;
    }

    private static int GetHighestRegularSeason(string seriesDir)
    {
        var maxSeason = 0;
        foreach (var sDir in Directory.EnumerateDirectories(seriesDir, "Season *"))
        {
            var sName = Path.GetFileName(sDir);
            if (sName.Length > 7 && int.TryParse(sName[7..].Trim(), out var sNum) && sNum > maxSeason)
            {
                maxSeason = sNum;
            }
        }

        return maxSeason;
    }

    internal static (int? AirsBeforeSeason, int? AirsBeforeEpisode, int? AirsAfterSeason) ComputeInlinePlacement(
        string specialAirDate,
        IReadOnlyList<(string AirDate, int Season, int Episode)> sortedRegularEpisodes)
    {
        if (string.IsNullOrWhiteSpace(specialAirDate) || sortedRegularEpisodes.Count == 0)
        {
            return (null, null, null);
        }

        foreach (var ep in sortedRegularEpisodes)
        {
            if (string.CompareOrdinal(ep.AirDate, specialAirDate) >= 0)
            {
                return (ep.Season, ep.Episode, null);
            }
        }

        return (null, null, sortedRegularEpisodes[^1].Season);
    }

}
