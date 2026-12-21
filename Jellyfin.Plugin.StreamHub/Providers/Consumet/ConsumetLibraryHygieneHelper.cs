using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Enforces normalized exclusion matching, disk pruning of excluded folders,
/// and retroactive deduplication of multi-version .strm files.
/// </summary>
internal static partial class ConsumetLibraryHygieneHelper
{
    private static readonly Regex SeasonEpisodeRx = new(@"S0*(?<s>\d+)E0*(?<e>\d+)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);

    internal static string NormalizeWords(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

    internal static bool IsExcludedMatch(IReadOnlyList<string> excludedTokens, params string?[] candidates)
    {
        if (excludedTokens.Count == 0)
        {
            return false;
        }

        foreach (var rawTok in excludedTokens)
        {
            if (string.IsNullOrWhiteSpace(rawTok))
            {
                continue;
            }

            var normTok = NormalizeToken(rawTok);
            var wordTok = NormalizeWords(rawTok);
            foreach (var cand in candidates)
            {
                if (string.IsNullOrWhiteSpace(cand))
                {
                    continue;
                }

                // Short single-word tokens (e.g. "nana", "1313") must match on word boundaries so "nana" never excludes "Banana Fish".
                if (normTok.Length <= 5 && !wordTok.Contains(' ', StringComparison.Ordinal))
                {
                    var paddedCand = $" {NormalizeWords(cand)} ";
                    if (!string.IsNullOrEmpty(wordTok) && paddedCand.Contains($" {wordTok} ", StringComparison.Ordinal))
                    {
                        return true;
                    }

                    continue;
                }

                if (cand.Contains(rawTok, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (normTok.Length >= 3 && NormalizeToken(cand).Contains(normTok, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static int PruneExcludedFolders(
        IEnumerable<string> roots,
        IReadOnlyList<string> excludedTokens,
        ILogger logger,
        Func<string, bool>? isProtected = null,
        Action<string, string, CanonicalTvRootHelper.SeriesIds?>? onDelete = null,
        bool dryRun = false)
    {
        if (excludedTokens.Count == 0)
        {
            return 0;
        }

        var removed = 0;
        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    if (!IsExcludedMatch(excludedTokens, name))
                    {
                        continue;
                    }

                    if (isProtected != null && isProtected(dir))
                    {
                        logger.LogInformation("Skipping excluded folder {Dir} because it is protected by a Seerr request.", dir);
                        continue;
                    }

                    var ids = CanonicalTvRootHelper.ReadSeriesIds(dir);
                    if (dryRun)
                    {
                        removed++;
                        logger.LogInformation("[DryRun] Would prune excluded folder {Dir} matching ConsumetExcludedShows.", dir);
                        continue;
                    }

                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        removed++;
                        onDelete?.Invoke(dir, "excluded", ids);
                        logger.LogInformation("Pruned excluded folder {Dir} matching ConsumetExcludedShows.", dir);
                    }
                    catch (IOException ex)
                    {
                        logger.LogDebug(ex, "Could not delete excluded folder {Dir}", dir);
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient filesystem errors
            }
        }

        return removed;
    }

    internal static int PruneOversizedSeries(IEnumerable<string> roots, int maxEpisodes, ILogger logger)
    {
        if (maxEpisodes <= 0)
        {
            return 0;
        }

        var removed = 0;
        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        var strmCount = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories)
                            .Count(f => !string.Equals(Path.GetFileName(f), "trailer.strm", StringComparison.OrdinalIgnoreCase));
                        if (strmCount <= maxEpisodes)
                        {
                            continue;
                        }

                        var hasRealVideo = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                            .Any(f => f.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
                                      f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                      f.EndsWith(".avi", StringComparison.OrdinalIgnoreCase));
                        if (hasRealVideo)
                        {
                            continue;
                        }

                        Directory.Delete(dir, recursive: true);
                        removed++;
                        logger.LogInformation("Pruned oversized .strm series {Dir} ({Count} > {Max} episodes).", dir, strmCount, maxEpisodes);
                    }
                    catch (IOException ex)
                    {
                        logger.LogDebug(ex, "Could not delete oversized series {Dir}", dir);
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient filesystem errors
            }
        }

        return removed;
    }

    private static readonly SemaphoreSlim HygieneLock = new(1, 1);
    private static readonly TimeSpan HygieneCooldown = TimeSpan.FromMinutes(10);
    private static DateTime _lastHygieneUtc = DateTime.MinValue;

    /// <summary>Resets hygiene cooldown state (for unit tests).</summary>
    internal static void ResetHygieneCooldownForTests() => _lastHygieneUtc = DateTime.MinValue;

    internal static int DeduplicateSeasonAndMovieStrms(
        IEnumerable<string> tvRoots,
        IEnumerable<string> movieRoots,
        bool enableMultiVersionFiles,
        ILogger logger,
        bool bypassCooldown = false)
    {
        if (enableMultiVersionFiles)
        {
            return 0;
        }

        if (!bypassCooldown && DateTime.UtcNow - _lastHygieneUtc < HygieneCooldown)
        {
            return 0;
        }

        if (!HygieneLock.Wait(0))
        {
            return 0;
        }

        try
        {
            if (!bypassCooldown && DateTime.UtcNow - _lastHygieneUtc < HygieneCooldown)
            {
                return 0;
            }

            var collapsed = 0;
            foreach (var tvRoot in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var showDir in Directory.EnumerateDirectories(tvRoot))
                    {
                        foreach (var seasonDir in Directory.EnumerateDirectories(showDir, "Season *"))
                        {
                            collapsed += CollapseDuplicateStrmsInDir(seasonDir, isSeasonDir: true);
                        }
                    }
                }
                catch (IOException)
                {
                    // Ignore transient FUSE errors
                }
            }

            foreach (var movieRoot in movieRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var movieDir in Directory.EnumerateDirectories(movieRoot))
                    {
                        collapsed += CollapseDuplicateStrmsInDir(movieDir, isSeasonDir: false);
                    }
                }
                catch (IOException)
                {
                    // Ignore transient FUSE errors
                }
            }

            _lastHygieneUtc = DateTime.UtcNow;
            if (collapsed > 0)
            {
                logger.LogInformation("Library hygiene: collapsed {Count} duplicate multi-version/stale .strm files.", collapsed);
            }

            return collapsed;
        }
        finally
        {
            HygieneLock.Release();
        }
    }

    internal static int CollapseDuplicateStrmsInDir(string dir, bool isSeasonDir)
    {
        if (!Directory.Exists(dir))
        {
            return 0;
        }

        var removed = 0;
        var strms = Directory.GetFiles(dir, "*.strm")
            .Where(f => !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (strms.Count == 0)
        {
            return 0;
        }

        if (isSeasonDir)
        {
            var groups = strms
                .Select(f => (Path: f, Match: SeasonEpisodeRx.Match(Path.GetFileName(f))))
                .Where(x => x.Match.Success)
                .GroupBy(x => $"S{int.Parse(x.Match.Groups["s"].Value):D2}E{int.Parse(x.Match.Groups["e"].Value):D2}", StringComparer.OrdinalIgnoreCase);

            foreach (var g in groups)
            {
                var files = g.Select(x => x.Path).ToList();
                var hasMultiTag = files.Any(f =>
                    f.EndsWith(" - [English (Dub)].strm", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(" - [Japanese (Sub)].strm", StringComparison.OrdinalIgnoreCase));
                if (files.Count <= 1 && !hasMultiTag)
                {
                    continue;
                }

                // Prefer real/higher-priority URL (DirectStream > Consumet), unsuffixed canonical .strm, non-generic episode title, existing .nfo
                var keep = files
                    .OrderByDescending(CanonicalTvRootHelper.GetEpisodeFilePriority)
                    .ThenBy(f => f.EndsWith(" - [English (Dub)].strm", StringComparison.OrdinalIgnoreCase) ||
                                  f.EndsWith(" - [Japanese (Sub)].strm", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(f => Regex.IsMatch(Path.GetFileName(f), @"-\s*Episode\s+\d+(?:\s*-\s*\[.*\])?\.strm$", RegexOptions.IgnoreCase) ? 1 : 0)
                    .ThenBy(f => File.Exists(Path.ChangeExtension(f, ".nfo")) ? 0 : 1)
                    .ThenBy(f => f.EndsWith(" - [Japanese (Sub)].strm", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .First();

                var targetPath = keep
                    .Replace(" - [English (Dub)].strm", ".strm", StringComparison.OrdinalIgnoreCase)
                    .Replace(" - [Japanese (Sub)].strm", ".strm", StringComparison.OrdinalIgnoreCase);

                try
                {
                    var url = File.ReadAllText(keep).Trim();
                    url = Regex.Replace(url, @"[?&]category=(?:sub|dub)$", string.Empty, RegexOptions.IgnoreCase);
                    if (!string.Equals(keep, targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        File.WriteAllText(targetPath, url);
                        var keepNfo = Path.ChangeExtension(keep, ".nfo");
                        var targetNfo = Path.ChangeExtension(targetPath, ".nfo");
                        if (File.Exists(keepNfo) && !File.Exists(targetNfo))
                        {
                            File.Move(keepNfo, targetNfo);
                        }
                    }

                    foreach (var f in files)
                    {
                        if (string.Equals(f, targetPath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        File.Delete(f);
                        var nfo = Path.ChangeExtension(f, ".nfo");
                        if (File.Exists(nfo)) File.Delete(nfo);
                        removed++;
                    }
                }
                catch (IOException)
                {
                    // Ignore transient lock
                }
            }
        }
        else
        {
            var hasMultiTag = strms.Any(f =>
                f.EndsWith(" - [English (Dub)].strm", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(" - [Japanese (Sub)].strm", StringComparison.OrdinalIgnoreCase));
            if (strms.Count > 1 || hasMultiTag)
            {
                var keep = strms.FirstOrDefault(f =>
                        !f.EndsWith(" - [English (Dub)].strm", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(" - [Japanese (Sub)].strm", StringComparison.OrdinalIgnoreCase))
                    ?? strms.FirstOrDefault(f => f.EndsWith(" - [Japanese (Sub)].strm", StringComparison.OrdinalIgnoreCase))
                    ?? strms[0];
                var targetPath = keep
                    .Replace(" - [English (Dub)].strm", ".strm", StringComparison.OrdinalIgnoreCase)
                    .Replace(" - [Japanese (Sub)].strm", ".strm", StringComparison.OrdinalIgnoreCase);
                try
                {
                    var url = Regex.Replace(File.ReadAllText(keep).Trim(), @"[?&]category=(?:sub|dub)$", string.Empty, RegexOptions.IgnoreCase);
                    if (!string.Equals(keep, targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        File.WriteAllText(targetPath, url);
                        var keepNfo = Path.ChangeExtension(keep, ".nfo");
                        var targetNfo = Path.ChangeExtension(targetPath, ".nfo");
                        if (File.Exists(keepNfo) && !File.Exists(targetNfo))
                        {
                            File.Move(keepNfo, targetNfo);
                        }
                    }

                    foreach (var f in strms)
                    {
                        if (string.Equals(f, targetPath, StringComparison.OrdinalIgnoreCase)) continue;
                        File.Delete(f);
                        var nfo = Path.ChangeExtension(f, ".nfo");
                        if (File.Exists(nfo)) File.Delete(nfo);
                        removed++;
                    }
                }
                catch (IOException)
                {
                    // Ignore transient lock
                }
            }
        }

        return removed;
    }

    internal static bool IsWatchPlayable(ConsumetWatchResponse? watch) =>
        watch?.Sources?.Any(s => !string.IsNullOrWhiteSpace(s.Url)) == true;

    internal static bool HasValidPoster(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return false;
        }

        var jpg = Path.Combine(dir, "poster.jpg");
        if (File.Exists(jpg) && new FileInfo(jpg).Length > 1024)
        {
            return true;
        }

        var png = Path.Combine(dir, "poster.png");
        return File.Exists(png) && new FileInfo(png).Length > 1024;
    }

    // Only match explicit anime sequel release tags (e.g. "II-11", "2nd Season", "Season 2"), never episode titles like "Fancyman Part 2".
    private static readonly Regex SequelSeasonTwoRx = new(
        @"(?:\bII[-\s._]+\d{1,3}\b|\b2nd[\s._-]+Season\b|\bSeason[\s._-]+2\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static bool IsBrokenEpisodeNfo(string nfoPath)
    {
        if (!File.Exists(nfoPath))
        {
            return false;
        }

        try
        {
            var doc = System.Xml.Linq.XDocument.Load(nfoPath);
            var root = doc.Root;
            if (root is null || !string.Equals(root.Name.LocalName, "episodedetails", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var seasonText = root.Element("season")?.Value?.Trim();
            var episodeText = root.Element("episode")?.Value?.Trim();
            if (string.IsNullOrEmpty(seasonText) || string.IsNullOrEmpty(episodeText))
            {
                return true;
            }

            var title = root.Element("title")?.Value?.Trim();
            var showTitle = root.Element("showtitle")?.Value?.Trim();
            var plot = root.Element("plot")?.Value?.Trim();
            var locked = string.Equals(root.Element("lockdata")?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

            var titleEqualsShow = !string.IsNullOrEmpty(title) &&
                                  !string.IsNullOrEmpty(showTitle) &&
                                  string.Equals(title, showTitle, StringComparison.OrdinalIgnoreCase);
            var hasPlot = AnimeNfoBuilder.IsValidPlot(plot);

            if (titleEqualsShow && !hasPlot)
            {
                return true;
            }

            if (locked && (!hasPlot || AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(title, showTitle)))
            {
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            return true;
        }
    }

    internal static int RepairOrRemoveBrokenEpisodeNfos(IEnumerable<string> tvRoots, ILogger logger)
    {
        var removed = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    foreach (var seasonDir in Directory.EnumerateDirectories(showDir, "Season *"))
                    {
                        foreach (var nfo in Directory.EnumerateFiles(seasonDir, "*.nfo", SearchOption.TopDirectoryOnly))
                        {
                            if (!IsBrokenEpisodeNfo(nfo))
                            {
                                continue;
                            }

                            try
                            {
                                File.Delete(nfo);
                                removed++;
                                logger.LogInformation("Removed broken/incomplete episode NFO {Nfo} for clean metadata refresh.", nfo);
                            }
                            catch (IOException ex)
                            {
                                logger.LogDebug(ex, "Could not delete broken NFO {Nfo}", nfo);
                            }
                        }
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient mount error
            }
        }

        return removed;
    }

    internal static int RelocateMisfiledSequelEpisodes(IEnumerable<string> tvRoots, ILogger logger)
    {
        var relocated = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    var s1Dir = Path.Combine(showDir, "Season 01");
                    if (!Directory.Exists(s1Dir))
                    {
                        continue;
                    }

                    foreach (var file in Directory.EnumerateFiles(s1Dir, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        var ext = Path.GetExtension(file);
                        if (!string.Equals(ext, ".mkv", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".strm", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var name = Path.GetFileName(file);
                        // Never relocate Emby episodes or files whose only match is inside an episode title.
                        if (name.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var match = SequelSeasonTwoRx.Match(name);
                        if (!match.Success)
                        {
                            continue;
                        }

                        var s2Dir = Path.Combine(showDir, "Season 02");
                        Directory.CreateDirectory(s2Dir);
                        var newName = Regex.Replace(name, @"S01E(?<ep>\d{1,3})", "S02E${ep}", RegexOptions.IgnoreCase);
                        var dest = Path.Combine(s2Dir, newName);
                        if (File.Exists(dest))
                        {
                            continue;
                        }

                        try
                        {
                            File.Move(file, dest);
                            var sidecarNfo = Path.ChangeExtension(file, ".nfo");
                            if (File.Exists(sidecarNfo))
                            {
                                var destNfo = Path.ChangeExtension(dest, ".nfo");
                                if (!File.Exists(destNfo))
                                {
                                    File.Move(sidecarNfo, destNfo);
                                }
                            }

                            relocated++;
                            logger.LogInformation("Relocated misfiled Season 2 episode {Src} -> {Dest}", file, dest);
                        }
                        catch (IOException ex)
                        {
                            logger.LogDebug(ex, "Could not relocate misfiled sequel episode {File}", file);
                        }
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient mount error
            }
        }

        return relocated;
    }
}
