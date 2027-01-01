using System.Text.RegularExpressions;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Cross-root canonical series resolution and duplicate folder consolidation.
/// </summary>
internal static partial class CanonicalTvRootHelper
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

        return DeduplicateCanonicalPaths(candidates)
            .OrderBy(GetRootPriority)
            .ToList();
    }

    /// <summary>
    /// Resolves symlinks (e.g. /data/tv -&gt; /data/merged/tv) and removes duplicate directory entries
    /// so sequential hygiene/sync passes never walk the same mount or Google Drive FUSE tree twice.
    /// </summary>
    internal static List<string> DeduplicateCanonicalPaths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Directory.Exists(raw))
            {
                continue;
            }

            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            var canonical = normalized;
            try
            {
                var target = new DirectoryInfo(normalized).ResolveLinkTarget(returnFinalTarget: true);
                if (target != null)
                {
                    var fullTarget = Path.IsPathRooted(target.FullName)
                        ? target.FullName
                        : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(normalized) ?? "/", target.FullName));
                    canonical = Path.TrimEndingDirectorySeparator(fullTarget);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Fall back to full path if symlink resolution fails.
            }

            if (seenTargets.Add(canonical))
            {
                result.Add(normalized);
            }
        }

        return result;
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

            var rootPriority = GetRootPriority(root);
            var rootBonus = rootPriority == 0 ? 100 : (rootPriority == 1 ? 20 : 0);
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

                    var hasReal = HasRealVideo(dir);
                    var mediaCount = CountMediaFiles(dir);
                    var effectiveRootBonus = hasReal
                        ? rootBonus + 300
                        : (rootPriority == 0 && mediaCount == 1 ? 5 : rootBonus + Math.Min(mediaCount, 50));

                    scored.Add((dir, score + effectiveRootBonus));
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

}
