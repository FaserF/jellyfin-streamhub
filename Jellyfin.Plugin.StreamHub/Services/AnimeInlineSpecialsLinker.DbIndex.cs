using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class AnimeInlineSpecialsLinker
{
    internal sealed record SeriesDbIndex(
        List<(string AirDate, int Season, int Episode)> Regular,
        Dictionary<int, int> MaxEpBySeason,
        int MaxRegularSeason,
        Dictionary<string, Episode> SpecialsByStem);

    private static Dictionary<string, SeriesDbIndex> BuildLibrarySeriesIndex(
        ILibraryManager libraryManager,
        IReadOnlyList<Episode> allEpisodes)
    {
        var index = new Dictionary<string, SeriesDbIndex>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in allEpisodes.Where(e => !e.SeriesId.Equals(Guid.Empty)).GroupBy(e => e.SeriesId))
        {
            var episodes = group.ToList();
            var seriesDir = libraryManager.GetItemById(group.Key)?.Path;
            if (string.IsNullOrWhiteSpace(seriesDir))
            {
                var samplePath = episodes.Select(e => e.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                seriesDir = string.IsNullOrWhiteSpace(samplePath)
                    ? null
                    : Path.GetDirectoryName(Path.GetDirectoryName(samplePath));
            }

            if (string.IsNullOrWhiteSpace(seriesDir))
            {
                continue;
            }

            var regular = new List<(string AirDate, int Season, int Episode)>();
            var maxEpBySeason = new Dictionary<int, int>();
            var maxRegularSeason = 0;
            var specialsByStem = new Dictionary<string, Episode>(StringComparer.OrdinalIgnoreCase);

            foreach (var ep in episodes)
            {
                if (ep.ParentIndexNumber == 0 && !string.IsNullOrWhiteSpace(ep.Path))
                {
                    var stem = Path.GetFileNameWithoutExtension(ep.Path);
                    if (!string.IsNullOrWhiteSpace(stem))
                    {
                        specialsByStem[stem] = ep;
                    }
                    continue;
                }

                if (ep.ParentIndexNumber is > 0 and var s)
                {
                    if (s > maxRegularSeason) maxRegularSeason = s;
                    if (ep.IndexNumber is > 0 and var e)
                    {
                        if (!maxEpBySeason.TryGetValue(s, out var cur) || e > cur)
                        {
                            maxEpBySeason[s] = e;
                        }

                        if (ep.PremiereDate.HasValue)
                        {
                            regular.Add((ep.PremiereDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), s, e));
                        }
                    }
                }
            }

            regular.Sort((a, b) => string.CompareOrdinal(a.AirDate, b.AirDate));
            var entry = new SeriesDbIndex(regular, maxEpBySeason, maxRegularSeason, specialsByStem);
            var trimmed = seriesDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            index[trimmed] = entry;
            var folderName = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(folderName))
            {
                index.TryAdd(folderName, entry);
            }
        }

        return index;
    }

    private static SeriesDbIndex? LookupSeriesDbIndex(Dictionary<string, SeriesDbIndex> dbIndex, string seriesDir)
    {
        var trimmed = seriesDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (dbIndex.TryGetValue(trimmed, out var exact))
        {
            return exact;
        }

        var folderName = Path.GetFileName(trimmed);
        return !string.IsNullOrWhiteSpace(folderName) && dbIndex.TryGetValue(folderName, out var byName)
            ? byName
            : null;
    }

    private static bool ShouldSkipSpecialNfoRead(
        string nfoPath,
        Episode dbEp,
        IReadOnlyDictionary<int, int> maxEpBySeason,
        int maxRegularSeason)
    {
        var isFanEdit = IsFanEditEpisode(nfoPath, dbEp.Name, dbEp.SeriesName) ||
                        Jellyfin.Plugin.StreamHub.Providers.AnimeKaiNfoReader.IsFanEditPath(nfoPath);
        if (isFanEdit)
        {
            return !dbEp.AirsBeforeSeasonNumber.HasValue &&
                   !dbEp.AirsBeforeEpisodeNumber.HasValue &&
                   !dbEp.AirsAfterSeasonNumber.HasValue;
        }

        if (dbEp.AirsBeforeSeasonNumber is > 0 &&
            IsValidInlinePlacement(dbEp.AirsBeforeSeasonNumber, dbEp.AirsBeforeEpisodeNumber, maxEpBySeason))
        {
            return true;
        }

        return dbEp.AirsAfterSeasonNumber is > 0 &&
               dbEp.AirsAfterSeasonNumber == maxRegularSeason &&
               !dbEp.PremiereDate.HasValue &&
               dbEp.ProductionYear is not >= 1900;
    }

    internal static string NormalizeSpecialTitleKey(string? fileNameOrTitle, string? showName)
    {
        var text = Path.HasExtension(fileNameOrTitle)
            ? Path.GetFileNameWithoutExtension(fileNameOrTitle) ?? string.Empty
            : fileNameOrTitle ?? string.Empty;
        text = Regex.Replace(text, @"\[[^\]]*\]", " ");
        text = EpisodeNumRegex.Replace(text, " ");
        var showNorm = NormalizeAlphaNum(CleanTitleKey(showName ?? string.Empty));
        var norm = NormalizeAlphaNum(text);
        while (showNorm.Length >= 4 && norm.StartsWith(showNorm, StringComparison.Ordinal) && norm.Length > showNorm.Length)
        {
            norm = norm[showNorm.Length..];
        }

        return norm;
    }

    internal static int DeduplicateSeasonZeroMovieLinks(string s0Dir, string showName)
    {
        if (!Directory.Exists(s0Dir))
        {
            return 0;
        }

        var mediaFiles = Directory.EnumerateFiles(s0Dir)
            .Where(f =>
            {
                var ext = Path.GetExtension(f);
                return ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase);
            })
            .Where(f => !Path.GetFileName(f).Contains("-trailer.", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var groups = mediaFiles
            .Select(f => (Path: f, Key: NormalizeSpecialTitleKey(Path.GetFileName(f), showName)))
            .Where(x => x.Key.Length >= 5)
            .GroupBy(x => x.Key, StringComparer.Ordinal);

        var removed = 0;
        foreach (var group in groups)
        {
            var items = group.Select(g => g.Path).ToList();
            if (items.Count <= 1)
            {
                continue;
            }

            // Only prune synthetic movie-link STRMs (created without [EmbyEpisode-) when another copy exists.
            var ordered = items
                .OrderBy(f => f.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(f => f.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var keep = ordered[0];
            foreach (var dup in ordered.Skip(1))
            {
                if (!dup.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) ||
                    dup.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    if (string.Equals(dup, keep, StringComparison.OrdinalIgnoreCase)) continue;
                    File.Delete(dup);
                    var nfo = Path.ChangeExtension(dup, ".nfo");
                    if (File.Exists(nfo)) File.Delete(nfo);
                    var thumb = Path.ChangeExtension(dup, null) + "-thumb.jpg";
                    if (File.Exists(thumb)) File.Delete(thumb);
                    removed++;
                }
                catch (IOException)
                {
                    // Ignore transient lock
                }
            }
        }

        return removed;
    }
}
