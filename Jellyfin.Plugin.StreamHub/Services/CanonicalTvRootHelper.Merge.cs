using System.Text.RegularExpressions;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class CanonicalTvRootHelper
{
    internal static (int MergedFiles, int RemovedDuplicates, int RemovedDirs) ConsolidateDuplicateSeriesFolders(
        IReadOnlyList<string> tvRoots,
        ILogger logger,
        Func<string, bool>? isProtected = null,
        Action<string, string, SeriesIds?>? onDelete = null,
        bool dryRun = false,
        IReadOnlyDictionary<string, SeriesIds>? preloadedIds = null)
    {
        var entries = new List<(string Dir, string Root, SeriesIds Ids, string NormTitle)>();
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var trimmed = Path.TrimEndingDirectorySeparator(dir);
                    var folderName = Path.GetFileName(trimmed);
                    SeriesIds? ids = null;
                    if (preloadedIds != null &&
                        (preloadedIds.TryGetValue(trimmed, out var exactIds) ||
                         (!string.IsNullOrWhiteSpace(folderName) && preloadedIds.TryGetValue(folderName, out exactIds))))
                    {
                        ids = exactIds;
                    }

                    ids ??= ReadSeriesIds(dir);
                    entries.Add((dir, root, ids, NormalizeTitle(folderName)));
                }
            }
            catch (IOException)
            {
                // Ignore transient mount errors
            }
        }

        var parent = Enumerable.Range(0, entries.Count).ToArray();
        int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb) parent[rb] = ra;
        }

        var idMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
        {
            var ids = entries[i].Ids;
            void Link(string prefix, string? val)
            {
                if (string.IsNullOrWhiteSpace(val)) return;
                var key = $"{prefix}:{val.Trim().ToLowerInvariant()}";
                if (idMap.TryGetValue(key, out var existing))
                {
                    Union(i, existing);
                }
                else
                {
                    idMap[key] = i;
                }
            }

            Link("tmdb", ids.TmdbId);
            Link("tvdb", ids.TvdbId);
            Link("imdb", ids.ImdbId);
            Link("anilist", ids.AniListId);
            if (entries[i].NormTitle.Length >= 4)
            {
                Link("title", entries[i].NormTitle);
            }
        }

        var groups = Enumerable.Range(0, entries.Count)
            .GroupBy(Find)
            .Where(g => g.Count() > 1);

        var merged = 0;
        var removedDups = 0;
        var removedDirs = 0;

        foreach (var group in groups)
        {
            var members = group
                .Select(i => entries[i])
                .OrderByDescending(e => HasRealVideo(e.Dir))
                .ThenBy(e => GetRootPriority(e.Root))
                .ThenByDescending(e => CountMediaFiles(e.Dir))
                .ThenByDescending(e => YearSuffixRx.IsMatch(Path.GetFileName(e.Dir)))
                .ThenByDescending(e => e.NormTitle.Length)
                .ThenBy(e => Path.GetFileName(e.Dir), StringComparer.OrdinalIgnoreCase)
                .ToList();

            var canonical = members[0].Dir;
            var canonicalEps = IndexEpisodesByKey(canonical);

            foreach (var dup in members.Skip(1))
            {
                if (isProtected != null && isProtected(dup.Dir))
                {
                    logger.LogInformation("Skipping consolidation removal of {Dup} because it is protected by a Seerr request.", dup.Dir);
                    continue;
                }

                if (dryRun)
                {
                    logger.LogInformation("[DryRun] Would consolidate duplicate series folder {Dup} -> {Canonical}", dup.Dir, canonical);
                    continue;
                }

                var dupEps = IndexEpisodesByKey(dup.Dir);
                var allEpisodesAccountedFor = true;
                foreach (var (epKey, files) in dupEps)
                {
                    var bestDup = files.OrderByDescending(GetEpisodeFilePriority).First();
                    var bestDupPrio = GetEpisodeFilePriority(bestDup);

                    if (canonicalEps.TryGetValue(epKey, out var existingList) && existingList.Count > 0)
                    {
                        var bestCan = existingList.OrderByDescending(GetEpisodeFilePriority).First();
                        var bestCanPrio = GetEpisodeFilePriority(bestCan);

                        if (bestDupPrio > bestCanPrio && !RealVideoExtensions.Contains(Path.GetExtension(bestCan)))
                        {
                            if (MoveEpisodeToCanonical(bestDup, canonical, epKey.Season, logger))
                            {
                                DeleteWithSidecar(bestCan);
                                removedDups++;
                                merged++;
                            }
                            else
                            {
                                allEpisodesAccountedFor = false;
                            }
                        }
                        else if (IsNonEmptyMediaFile(bestCan))
                        {
                            foreach (var f in files.Where(f => !RealVideoExtensions.Contains(Path.GetExtension(f))))
                            {
                                DeleteWithSidecar(f);
                                removedDups++;
                            }
                        }
                    }
                    else if (MoveEpisodeToCanonical(bestDup, canonical, epKey.Season, logger))
                    {
                        canonicalEps[epKey] = new List<string> { bestDup };
                        merged++;
                    }
                    else
                    {
                        allEpisodesAccountedFor = false;
                    }
                }

                if (!allEpisodesAccountedFor)
                {
                    logger.LogWarning("Keeping duplicate folder {Dup} because one or more episodes could not be merged into {Canonical}.", dup.Dir, canonical);
                    continue;
                }

                if (DeleteDirectoryIfNoRealVideo(dup.Dir))
                {
                    removedDirs++;
                    onDelete?.Invoke(dup.Dir, $"consolidated_into:{canonical}", dup.Ids);
                    logger.LogInformation("Consolidated and removed duplicate series folder {Dup} -> {Canonical}", dup.Dir, canonical);
                }
            }
        }

        return (merged, removedDups, removedDirs);
    }

    private static bool IsNonEmptyMediaFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool MoveEpisodeToCanonical(string srcFile, string canonicalShowDir, int season, ILogger logger)
    {
        try
        {
            if (!IsNonEmptyMediaFile(srcFile))
            {
                return false;
            }

            var destSeasonDir = Path.Combine(canonicalShowDir, $"Season {season:D2}");
            Directory.CreateDirectory(destSeasonDir);
            var destFile = Path.Combine(destSeasonDir, Path.GetFileName(srcFile));
            if (File.Exists(destFile))
            {
                return IsNonEmptyMediaFile(destFile);
            }

            try
            {
                File.Move(srcFile, destFile);
            }
            catch (IOException)
            {
                // Cross-mount move (e.g. /data/animekai -> /data/merged/tv FUSE): copy, verify, then delete.
                File.Copy(srcFile, destFile, overwrite: false);
                if (!IsNonEmptyMediaFile(destFile))
                {
                    return false;
                }

                File.Delete(srcFile);
            }

            var srcNfo = Path.ChangeExtension(srcFile, ".nfo");
            if (File.Exists(srcNfo))
            {
                var destNfo = Path.ChangeExtension(destFile, ".nfo");
                if (!File.Exists(destNfo))
                {
                    try
                    {
                        File.Move(srcNfo, destNfo);
                    }
                    catch (IOException)
                    {
                        File.Copy(srcNfo, destNfo, overwrite: false);
                        if (new FileInfo(destNfo).Length > 0)
                        {
                            File.Delete(srcNfo);
                        }
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not move {Src} to canonical dir {Dest}", srcFile, canonicalShowDir);
            return false;
        }
    }

    private static void DeleteWithSidecar(string filePath)
    {
        try
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            var nfo = Path.ChangeExtension(filePath, ".nfo");
            if (File.Exists(nfo)) File.Delete(nfo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore transient lock or read-only sidecar
        }
    }

    internal static bool DeleteDirectoryIfNoRealVideo(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            var hasRemainingMedia = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                .Any(f => RealVideoExtensions.Contains(Path.GetExtension(f)) ||
                          (string.Equals(Path.GetExtension(f), ".strm", StringComparison.OrdinalIgnoreCase) &&
                           !string.Equals(Path.GetFileName(f), "trailer.strm", StringComparison.OrdinalIgnoreCase) &&
                           !Path.GetFileName(f).EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase)));
            if (hasRemainingMedia) return false;
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool HasRealVideo(string showDir)
    {
        try
        {
            return Directory.Exists(showDir) &&
                   Directory.EnumerateFiles(showDir, "*.*", SearchOption.AllDirectories)
                       .Any(f => RealVideoExtensions.Contains(Path.GetExtension(f)));
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static int CountMediaFiles(string showDir)
    {
        try
        {
            return Directory.EnumerateFiles(showDir, "*.*", SearchOption.AllDirectories)
                .Count(f => RealVideoExtensions.Contains(Path.GetExtension(f)) ||
                            (string.Equals(Path.GetExtension(f), ".strm", StringComparison.OrdinalIgnoreCase) &&
                             !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase)));
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static Dictionary<(int Season, int Episode), List<string>> IndexEpisodesByKey(string showDir)
    {
        var map = new Dictionary<(int, int), List<string>>();
        if (!Directory.Exists(showDir)) return map;

        try
        {
            foreach (var seasonDir in Directory.EnumerateDirectories(showDir))
            {
                var sm = SeasonDirRx.Match(Path.GetFileName(seasonDir));
                if (!sm.Success) continue;
                var dirSeason = int.Parse(sm.Groups["num"].Value);
                foreach (var file in Directory.EnumerateFiles(seasonDir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    var ext = Path.GetExtension(file);
                    if (!RealVideoExtensions.Contains(ext) &&
                        !(string.Equals(ext, ".strm", StringComparison.OrdinalIgnoreCase) && !file.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var m = SeasonEpRx.Match(Path.GetFileName(file));
                    if (!m.Success) continue;
                    var key = (dirSeason, int.Parse(m.Groups["e"].Value));
                    if (!map.TryGetValue(key, out var list))
                    {
                        list = new List<string>();
                        map[key] = list;
                    }

                    list.Add(file);
                }
            }
        }
        catch (IOException)
        {
            // Ignore transient mount error
        }

        return map;
    }

    private static bool SameId(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) &&
        !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? NonEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
