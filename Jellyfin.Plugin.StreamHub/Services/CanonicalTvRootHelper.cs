using System.Text.RegularExpressions;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Cross-root canonical series resolution and duplicate folder consolidation.
/// </summary>
internal static class CanonicalTvRootHelper
{
    private static readonly Regex SeasonDirRx = new(@"^Season\s+(?<num>\d{1,3})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SeasonEpRx = new(@"S0*(?<s>\d{1,2})E0*(?<e>\d{1,4})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex YearSuffixRx = new(@"\s*\(\d{4}\)\s*$", RegexOptions.Compiled);
    private static readonly Regex EmbyTagRx = new(@"\s*\[EmbySeries-[^\]]+\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> RealVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm", ".wmv"
    };

    internal sealed record SeriesIds(string? TmdbId, string? TvdbId, string? ImdbId, string? AniListId)
    {
        public bool HasAny =>
            !string.IsNullOrWhiteSpace(TmdbId) ||
            !string.IsNullOrWhiteSpace(TvdbId) ||
            !string.IsNullOrWhiteSpace(ImdbId) ||
            !string.IsNullOrWhiteSpace(AniListId);
    }

    internal static IReadOnlyList<string> GetAllTvRoots(PluginConfiguration config)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(config.TvStoragePath))
        {
            candidates.Add(config.TvStoragePath.Trim());
        }

        candidates.Add("/data/tv");

        if (!string.IsNullOrWhiteSpace(config.DedicatedStoragePath))
        {
            candidates.Add(AnimeStorageLinker.ResolveTvStorageRoot(config.DedicatedStoragePath.Trim()));
        }
        else
        {
            candidates.Add("/data/animekai/tv");
        }

        const string dexterTvDir = "/data/streams/dexter/tv";
        if (Directory.Exists(dexterTvDir))
        {
            candidates.Add(dexterTvDir);
        }

        const string embyProfilesDir = "/data/emby/profiles";
        if (Directory.Exists(embyProfilesDir))
        {
            try
            {
                foreach (var profileDir in Directory.EnumerateDirectories(embyProfilesDir))
                {
                    var profileTv = Path.Combine(profileDir, "tv");
                    if (Directory.Exists(profileTv))
                    {
                        candidates.Add(profileTv);
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient mount errors
            }
        }

        return candidates
            .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(GetRootPriority)
            .ToList();
    }

    /// <summary>
    /// Returns only local/StreamHub TV roots suitable for fast recursive hygiene scans
    /// (excludes huge external Emby profile mirrors that cause multi-hour FUSE walks).
    /// </summary>
    internal static IReadOnlyList<string> GetLocalHygieneTvRoots(PluginConfiguration config)
    {
        return GetAllTvRoots(config)
            .Where(r => !r.Replace('\\', '/').Contains("/emby/profiles/", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    internal static int GetRootPriority(string rootPath)
    {
        var norm = rootPath.Replace('\\', '/').TrimEnd('/');
        if (norm.Contains("/animekai/", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith("/animekai", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (norm.Contains("/emby/", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith("/emby", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (string.Equals(norm, "/data/tv", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith("/tv", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return 3;
    }

    internal static string NormalizeTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = EmbyTagRx.Replace(raw, string.Empty);
        cleaned = YearSuffixRx.Replace(cleaned, string.Empty);
        return Regex.Replace(cleaned.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);
    }

    internal static SeriesIds ReadSeriesIds(string showDir)
    {
        var nfoPath = Path.Combine(showDir, "tvshow.nfo");
        if (!File.Exists(nfoPath))
        {
            return new SeriesIds(null, null, null, null);
        }

        try
        {
            var doc = XDocument.Load(nfoPath);
            var root = doc.Root;
            if (root is null)
            {
                return new SeriesIds(null, null, null, null);
            }

            string? ReadUniqueId(string type) =>
                root.Elements("uniqueid")
                    .FirstOrDefault(e => string.Equals(e.Attribute("type")?.Value, type, StringComparison.OrdinalIgnoreCase))
                    ?.Value?.Trim();

            var tmdb = NonEmpty(root.Element("tmdbid")?.Value) ?? NonEmpty(ReadUniqueId("tmdb"));
            var tvdb = NonEmpty(root.Element("tvdbid")?.Value) ?? NonEmpty(ReadUniqueId("tvdb"));
            var imdb = NonEmpty(root.Element("imdbid")?.Value) ?? NonEmpty(root.Element("imdb_id")?.Value) ?? NonEmpty(ReadUniqueId("imdb"));
            var aniList = NonEmpty(root.Element("anilistid")?.Value) ?? NonEmpty(ReadUniqueId("anilist"));

            return new SeriesIds(tmdb, tvdb, imdb, aniList);
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            return new SeriesIds(null, null, null, null);
        }
    }

    internal static string? FindCanonicalSeriesDir(
        IReadOnlyList<string> tvRoots,
        SeriesIds? ids,
        string? title,
        int? year = null)
    {
        var normTitle = NormalizeTitle(title);
        var scored = new List<(string Dir, int Score)>();

        foreach (var root in tvRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            var rootBonus = GetRootPriority(root) == 0 ? 100 : (GetRootPriority(root) == 1 ? 20 : 0);
            IEnumerable<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(root);
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var dir in dirs)
            {
                var score = 0;
                if (ids is { HasAny: true })
                {
                    var dirIds = ReadSeriesIds(dir);
                    if (SameId(ids.TmdbId, dirIds.TmdbId)) score += 1000;
                    if (SameId(ids.TvdbId, dirIds.TvdbId)) score += 1000;
                    if (SameId(ids.ImdbId, dirIds.ImdbId)) score += 1000;
                    if (SameId(ids.AniListId, dirIds.AniListId)) score += 800;
                }

                if (score == 0 && normTitle.Length >= 3)
                {
                    var dirNorm = NormalizeTitle(Path.GetFileName(dir));
                    if (string.Equals(dirNorm, normTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 500;
                    }
                    else if (dirNorm.Length >= 8 && normTitle.Length >= 8 &&
                             (dirNorm.StartsWith(normTitle, StringComparison.OrdinalIgnoreCase) ||
                              normTitle.StartsWith(dirNorm, StringComparison.OrdinalIgnoreCase)))
                    {
                        score += 250;
                    }
                }

                if (score > 0)
                {
                    if (year is > 1900 && Path.GetFileName(dir).Contains($"({year.Value})", StringComparison.Ordinal))
                    {
                        score += 10;
                    }

                    scored.Add((dir, score + rootBonus));
                }
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .Select(x => x.Dir)
            .FirstOrDefault();
    }

    internal static int GetEpisodeFilePriority(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (RealVideoExtensions.Contains(ext))
        {
            return 300;
        }

        if (!string.Equals(ext, ".strm", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        try
        {
            var url = File.ReadAllText(filePath).Trim();
            if (url.Contains("/StreamHub/DirectStream/", StringComparison.OrdinalIgnoreCase))
            {
                return 200;
            }

            if (Path.GetFileName(filePath).Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase))
            {
                return 150;
            }

            if (url.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("/StreamHub/Stream/consumet/", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("consumet-proxy", StringComparison.OrdinalIgnoreCase))
            {
                return 100;
            }
        }
        catch (IOException)
        {
            return 10;
        }

        return 50;
    }

    internal static (int MergedFiles, int RemovedDuplicates, int RemovedDirs) ConsolidateDuplicateSeriesFolders(
        IReadOnlyList<string> tvRoots,
        ILogger logger,
        Func<string, bool>? isProtected = null,
        Action<string, string, SeriesIds?>? onDelete = null,
        bool dryRun = false)
    {
        var entries = new List<(string Dir, string Root, SeriesIds Ids, string NormTitle)>();
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    entries.Add((dir, root, ReadSeriesIds(dir), NormalizeTitle(Path.GetFileName(dir))));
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
                .OrderBy(e => GetRootPriority(e.Root))
                .ThenByDescending(e => CountMediaFiles(e.Dir))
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
                        }
                        else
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

    private static bool MoveEpisodeToCanonical(string srcFile, string canonicalShowDir, int season, ILogger logger)
    {
        try
        {
            var destSeasonDir = Path.Combine(canonicalShowDir, $"Season {season:D2}");
            Directory.CreateDirectory(destSeasonDir);
            var destFile = Path.Combine(destSeasonDir, Path.GetFileName(srcFile));
            if (File.Exists(destFile))
            {
                return false;
            }

            File.Move(srcFile, destFile);
            var srcNfo = Path.ChangeExtension(srcFile, ".nfo");
            if (File.Exists(srcNfo))
            {
                var destNfo = Path.ChangeExtension(destFile, ".nfo");
                if (!File.Exists(destNfo))
                {
                    File.Move(srcNfo, destNfo);
                }
            }

            return true;
        }
        catch (IOException ex)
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
        catch (IOException)
        {
            // Ignore transient lock
        }
    }

    private static bool DeleteDirectoryIfNoRealVideo(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            var hasReal = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                .Any(f => RealVideoExtensions.Contains(Path.GetExtension(f)));
            if (hasReal) return false;
            Directory.Delete(dir, recursive: true);
            return true;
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
