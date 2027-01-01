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

internal static partial class AnimeInlineSpecialsLinker
{
    private static async Task<string?> TryLinkMovieToParentSeriesAsync(
        string movieDir,
        IReadOnlyList<(string Dir, string NormKey, string CleanName)> seriesDirs,
        Dictionary<string, SeriesDbIndex>? dbIndex,
        CancellationToken ct)
    {
        // Filter by folder name before touching any file over rclone/mergerfs.
        var normFolder = NormalizeAlphaNum(CleanTitleKey(Path.GetFileName(movieDir)));
        string? parentDir = null;
        var bestLen = 0;
        foreach (var (sDir, sNorm, _) in seriesDirs)
        {
            if (sNorm.Length < 8) continue;
            if (normFolder.StartsWith(sNorm, StringComparison.Ordinal) && sNorm.Length > bestLen)
            {
                parentDir = sDir;
                bestLen = sNorm.Length;
            }
        }

        if (string.IsNullOrWhiteSpace(parentDir))
        {
            return null;
        }

        var movieNfo = Path.Combine(movieDir, "movie.nfo");
        var strmFile = Directory.EnumerateFiles(movieDir, "*.strm")
            .FirstOrDefault(f => !Path.GetFileName(f).Contains("-trailer.", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(strmFile) || !File.Exists(movieNfo))
        {
            return null;
        }

        var streamUrl = (await File.ReadAllTextAsync(strmFile, ct).ConfigureAwait(false)).Trim();
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            return null;
        }

        var doc = XDocument.Load(movieNfo);
        var root = doc.Root;
        if (root == null) return null;

        var movieTitle = (root.Element("title")?.Value ?? Path.GetFileName(movieDir)).Trim();

        var s0Dir = Path.Combine(parentDir, "Season 00");
        Directory.CreateDirectory(s0Dir);

        var showName = CleanTitleKey(Path.GetFileName(parentDir));
        var movieTitleKey = NormalizeSpecialTitleKey(movieTitle, showName);

        // Skip if this movie URL or normalized title is already linked in Season 00
        var maxEp = 0;
        foreach (var existingFile in Directory.EnumerateFiles(s0Dir))
        {
            var ext = Path.GetExtension(existingFile);
            if (!ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var existingName = Path.GetFileName(existingFile);
            var m = EpisodeNumRegex.Match(existingName);
            if (m.Success && int.TryParse(m.Groups["e"].Value, out var en) && en > maxEp)
            {
                maxEp = en;
            }

            if (movieTitleKey.Length >= 5 &&
                string.Equals(NormalizeSpecialTitleKey(existingName, showName), movieTitleKey, StringComparison.Ordinal))
            {
                return null;
            }

            if (!ext.Equals(".strm", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var existingUrl = (await File.ReadAllTextAsync(existingFile, ct).ConfigureAwait(false)).Trim();
                if (string.Equals(existingUrl, streamUrl, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
            catch (IOException)
            {
                // ignore
            }
        }

        var nextEp = maxEp + 1;
        var safeMovie = string.Join("_", movieTitle.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        var baseName = $"{showName} - S00E{nextEp:D2} - {safeMovie}";
        var dstStrm = Path.Combine(s0Dir, $"{baseName}.strm");
        var dstNfo = Path.Combine(s0Dir, $"{baseName}.nfo");

        await AnimeStorageLinker.WriteIfChangedAsync(dstStrm, streamUrl, ct).ConfigureAwait(false);

        var plot = (root.Element("plot")?.Value ?? string.Empty).Trim();
        var aired = (root.Element("premiered")?.Value ?? root.Element("releasedate")?.Value ?? string.Empty).Trim();
        var year = (root.Element("year")?.Value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(aired) && year.Length == 4)
        {
            aired = $"{year}-07-01";
        }

        var thumb = root.Element("thumb")?.Value?.Trim();
        var runtime = root.Element("runtime")?.Value?.Trim();
        var dbEntry = dbIndex != null ? LookupSeriesDbIndex(dbIndex, parentDir) : null;
        var regular = dbEntry != null && dbEntry.Regular.Count > 0 ? dbEntry.Regular : CollectRegularEpisodeDates(parentDir);
        var (abs, abe, aas) = ComputeInlinePlacement(aired.Length >= 10 ? aired[..10] : aired, regular);
        if (!abs.HasValue && !aas.HasValue)
        {
            var maxS = dbEntry != null && dbEntry.MaxRegularSeason > 0 ? dbEntry.MaxRegularSeason : GetHighestRegularSeason(parentDir);
            if (maxS > 0) aas = maxS;
        }

        var epEl = new XElement("episodedetails",
            new XElement("title", movieTitle),
            new XElement("originaltitle", movieTitle),
            new XElement("showtitle", showName),
            new XElement("season", 0),
            new XElement("episode", nextEp),
            new XElement("plot", plot),
            new XElement("lockdata", "false"));
        if (!string.IsNullOrWhiteSpace(aired)) epEl.Add(new XElement("aired", aired));
        if (!string.IsNullOrWhiteSpace(runtime)) epEl.Add(new XElement("runtime", runtime));
        if (!string.IsNullOrWhiteSpace(thumb)) epEl.Add(new XElement("thumb", thumb));
        if (abs.HasValue && abe.HasValue)
        {
            epEl.Add(new XElement("airsbefore_season", abs.Value));
            epEl.Add(new XElement("airsbefore_episode", abe.Value));
        }
        else if (aas.HasValue)
        {
            epEl.Add(new XElement("airsafter_season", aas.Value));
        }

        var epDoc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), epEl);
        await AnimeStorageLinker.WriteIfChangedAsync(dstNfo, epDoc.Declaration + Environment.NewLine + epDoc, ct).ConfigureAwait(false);
        return parentDir;
    }

    private static readonly HashSet<string> RegularMediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".strm", ".avi", ".mov", ".m4v", ".ts", ".webm"
    };

    private static List<(string AirDate, int Season, int Episode)> CollectRegularEpisodeDates(string seriesDir)
    {
        var list = new List<(string, int, int)>();
        foreach (var sDir in Directory.EnumerateDirectories(seriesDir, "Season *"))
        {
            var sName = Path.GetFileName(sDir);
            if (string.Equals(sName, "Season 00", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var mediaStems = new HashSet<string>(
                Directory.EnumerateFiles(sDir)
                    .Where(f => RegularMediaExts.Contains(Path.GetExtension(f)))
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(s => !string.IsNullOrWhiteSpace(s))!,
                StringComparer.OrdinalIgnoreCase);

            foreach (var nfo in Directory.EnumerateFiles(sDir, "*.nfo"))
            {
                if (string.Equals(Path.GetFileName(nfo), "season.nfo", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var stem = Path.GetFileNameWithoutExtension(nfo);
                if (string.IsNullOrWhiteSpace(stem) || !mediaStems.Contains(stem))
                {
                    continue;
                }

                try
                {
                    var doc = XDocument.Load(nfo);
                    var r = doc.Root;
                    if (r == null) continue;
                    var ad = (r.Element("aired")?.Value ?? string.Empty).Trim();
                    if (ad.Length < 10) continue;
                    if (int.TryParse(r.Element("season")?.Value, out var s) && s > 0 &&
                        int.TryParse(r.Element("episode")?.Value, out var e) && e > 0)
                    {
                        list.Add((ad[..10], s, e));
                    }
                }
                catch (Exception)
                {
                    // ignore
                }
            }
        }

        list.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return list;
    }

    internal static Task<int> SyncLibrarySeasonZeroSpecialsAsync(
        ILibraryManager libraryManager,
        ILogger logger,
        CancellationToken cancellationToken) =>
        SyncLibrarySeasonZeroSpecialsAsync(libraryManager, logger, cancellationToken, null);

    internal static async Task<int> SyncLibrarySeasonZeroSpecialsAsync(
        ILibraryManager libraryManager,
        ILogger logger,
        CancellationToken cancellationToken,
        IReadOnlyList<Episode>? preloadedEpisodes)
    {
        var allEpisodes = preloadedEpisodes ?? LibraryQueryHelper.GetItemsPaged(
            libraryManager,
            new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                IsVirtualItem = false,
                Recursive = true
            }).OfType<Episode>().ToList();

        if (allEpisodes.Count == 0)
        {
            return 0;
        }

        var updated = 0;
        foreach (var group in allEpisodes.Where(e => !e.SeriesId.Equals(Guid.Empty)).GroupBy(e => e.SeriesId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var episodes = group.ToList();
            var specials = episodes.Where(e => e.ParentIndexNumber == 0).ToList();
            if (specials.Count == 0)
            {
                continue;
            }

            var regular = new List<(string AirDate, int Season, int Episode)>();
            var maxEpBySeason = new Dictionary<int, int>();
            var maxRegularSeason = 0;
            foreach (var ep in episodes)
            {
                if (ep.ParentIndexNumber is > 0 and var s)
                {
                    if (s > maxRegularSeason) maxRegularSeason = s;
                    if (ep.IndexNumber is > 0 and var e)
                    {
                        if (!maxEpBySeason.TryGetValue(s, out var cur) || e > cur) maxEpBySeason[s] = e;
                        if (ep.PremiereDate.HasValue)
                        {
                            regular.Add((ep.PremiereDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), s, e));
                        }
                    }
                }
            }

            string? seriesDir = null;
            if (regular.Count == 0 || maxEpBySeason.Count == 0)
            {
                seriesDir = libraryManager.GetItemById(group.Key)?.Path;
                if (string.IsNullOrWhiteSpace(seriesDir))
                {
                    var samplePath = episodes.Select(e => e.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                    seriesDir = string.IsNullOrWhiteSpace(samplePath) ? null : Path.GetDirectoryName(Path.GetDirectoryName(samplePath));
                }

                if (!string.IsNullOrWhiteSpace(seriesDir) && Directory.Exists(seriesDir))
                {
                    if (regular.Count == 0)
                    {
                        regular.AddRange(CollectRegularEpisodeDates(seriesDir));
                    }

                    maxRegularSeason = Math.Max(maxRegularSeason, GetHighestRegularSeason(seriesDir));
                    if (maxEpBySeason.Count == 0)
                    {
                        maxEpBySeason = BuildMaxEpisodeBySeason(seriesDir, regular);
                    }
                }
            }

            if (regular.Count == 0 && maxRegularSeason <= 0)
            {
                continue;
            }

            regular.Sort((a, b) => string.CompareOrdinal(a.AirDate, b.AirDate));

            foreach (var sp in specials)
            {
                if (IsFanEditEpisode(sp.Path, sp.Name, sp.SeriesName) ||
                    Jellyfin.Plugin.StreamHub.Providers.AnimeKaiNfoReader.IsFanEditPath(sp.Path))
                {
                    if (sp.AirsBeforeSeasonNumber.HasValue ||
                        sp.AirsBeforeEpisodeNumber.HasValue ||
                        sp.AirsAfterSeasonNumber.HasValue)
                    {
                        sp.AirsBeforeSeasonNumber = null;
                        sp.AirsBeforeEpisodeNumber = null;
                        sp.AirsAfterSeasonNumber = null;
                        try
                        {
                            await libraryManager.UpdateItemAsync(sp, sp.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                            updated++;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogDebug(ex, "Could not clear inline placement for fan-edit episode {Name}", sp.Name);
                        }
                    }
                    continue;
                }

                // Preserve valid explicit AirsBeforeSeasonNumber/AirsBeforeEpisodeNumber (TVDB story order).
                var hasInvalidPlacement = (sp.AirsBeforeSeasonNumber.HasValue && sp.AirsBeforeSeasonNumber.Value <= 0) ||
                                          (sp.AirsBeforeSeasonNumber is > 0 &&
                                           !IsValidInlinePlacement(sp.AirsBeforeSeasonNumber, sp.AirsBeforeEpisodeNumber, maxEpBySeason));
                if (sp.AirsBeforeSeasonNumber is > 0 && !hasInvalidPlacement)
                {
                    continue;
                }

                var aired = sp.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(aired) && sp.ProductionYear is >= 1900)
                {
                    aired = $"{sp.ProductionYear.Value}-07-01";
                }

                var (beforeSeason, beforeEp, afterSeason) = ComputeInlinePlacement(aired, regular);
                int? targetBeforeSeason = null;
                int? targetBeforeEp = null;
                int? targetAfterSeason = null;
                if (beforeSeason is > 0 && beforeEp is > 0)
                {
                    targetBeforeSeason = beforeSeason.Value;
                    targetBeforeEp = beforeEp.Value;
                }
                else if (afterSeason is > 0)
                {
                    targetAfterSeason = afterSeason.Value;
                }
                else if (hasInvalidPlacement)
                {
                    // Clear broken placement so undated special stays cleanly in Season 00.
                    targetBeforeSeason = null;
                    targetBeforeEp = null;
                    targetAfterSeason = null;
                }
                else if (sp.AirsAfterSeasonNumber is > 0)
                {
                    continue;
                }
                else if (maxRegularSeason > 0)
                {
                    targetAfterSeason = maxRegularSeason;
                }
                else
                {
                    continue;
                }

                if (sp.AirsBeforeSeasonNumber == targetBeforeSeason &&
                    sp.AirsBeforeEpisodeNumber == targetBeforeEp &&
                    sp.AirsAfterSeasonNumber == targetAfterSeason)
                {
                    continue;
                }

                sp.AirsBeforeSeasonNumber = targetBeforeSeason;
                sp.AirsBeforeEpisodeNumber = targetBeforeEp;
                sp.AirsAfterSeasonNumber = targetAfterSeason;

                try
                {
                    await libraryManager.UpdateItemAsync(sp, sp.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                    updated++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Could not update inline placement for Season 00 episode {Name}", sp.Name);
                }
            }
        }

        return updated;
    }

    private static bool IsFanEditEpisode(string? path, string? title, string? showTitle)
    {
        var combined = $"{path} {title} {showTitle}";
        return combined.Contains("[Arc ", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("The Perfect Run", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("One Pace", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("Naruto Kai", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("Bleach Kai", StringComparison.OrdinalIgnoreCase);
    }

    private static string CleanTitleKey(string s)
    {
        var noTag = Regex.Replace(s ?? string.Empty, @"\s*\[(?:tvdb|tmdb|imdb)id-[^\]]+\]\s*", string.Empty, RegexOptions.IgnoreCase);
        return Regex.Replace(noTag, @"\s*\(\d{4}\)\s*$", string.Empty).Trim();
    }

    private static string NormalizeAlphaNum(string s) =>
        new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
