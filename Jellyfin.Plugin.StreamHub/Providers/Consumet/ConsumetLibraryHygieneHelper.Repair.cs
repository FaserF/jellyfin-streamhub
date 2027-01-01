using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetLibraryHygieneHelper
{
    internal static int CollapseDuplicateStrmsInDir(string dir, bool isSeasonDir)
    {
        if (!Directory.Exists(dir) ||
            dir.Replace('\\', '/').Contains("/emby/profiles/", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var removed = 0;
        var strms = Directory.GetFiles(dir, "*.strm")
            .Where(f => !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase))
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return !name.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase) &&
                       !name.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase) &&
                       !name.Contains("[EmbyMovie-", StringComparison.OrdinalIgnoreCase);
            })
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
            var isPlaceholderTitle = !string.IsNullOrEmpty(title) &&
                                     Regex.IsMatch(title, @"^Episode\s+\d+(?:\.\d+)?$", RegexOptions.IgnoreCase);
            var hasProviderIds = !string.IsNullOrWhiteSpace(root.Element("tmdbid")?.Value) ||
                                 !string.IsNullOrWhiteSpace(root.Element("tvdbid")?.Value) ||
                                 !string.IsNullOrWhiteSpace(root.Element("imdbid")?.Value);
            var hasAired = !string.IsNullOrWhiteSpace(root.Element("aired")?.Value);

            if ((titleEqualsShow || isPlaceholderTitle) && !hasPlot && !hasProviderIds && !hasAired)
            {
                return true;
            }

            if (locked && (!hasPlot || AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(title, showTitle)))
            {
                return true;
            }

            // Locked episode NFOs with empty <streamdetails /> block Jellyfin from populating video/audio/subtitle metadata.
            if (locked)
            {
                var streamDetails = root.Element("fileinfo")?.Element("streamdetails");
                if (streamDetails is null || !streamDetails.HasElements)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            return true;
        }
    }

    /// <summary>
    /// Removes stale locked episode NFOs (or unlocks them in place) so Jellyfin refreshes metadata and stream details.
    /// </summary>
    internal static int UnlockLockedEpisodeNfos(IEnumerable<string> tvRoots, ILogger logger)
    {
        var unlocked = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    foreach (var nfo in Directory.EnumerateFiles(showDir, "*.nfo", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var text = File.ReadAllText(nfo);
                            if (!text.Contains("<lockdata>true</lockdata>", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            var updated = Regex.Replace(
                                text,
                                @"<lockdata>\s*true\s*</lockdata>",
                                "<lockdata>false</lockdata>",
                                RegexOptions.IgnoreCase);
                            if (!string.Equals(text, updated, StringComparison.Ordinal))
                            {
                                File.WriteAllText(nfo, updated, new System.Text.UTF8Encoding(false));
                                unlocked++;
                            }
                        }
                        catch (IOException ex)
                        {
                            logger.LogDebug(ex, "Could not unlock NFO {Nfo}", nfo);
                        }
                    }
                }
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Could not scan TV root {Root} for locked NFOs", root);
            }
        }

        if (unlocked > 0)
        {
            logger.LogInformation("Unlocked {Count} stale <lockdata>true</lockdata> NFO file(s) so Jellyfin can refresh metadata and stream details.", unlocked);
        }

        return unlocked;
    }

    /// <summary>
    /// Removes duplicate ' - [Mediathek Stream].strm' files (and sidecar .nfo/-thumb.jpg) whenever a canonical
    /// non-Mediathek .strm or real video file exists for the same SxxExx episode in the same season folder.
    /// </summary>
    internal static int CollapseMediathekStreamDuplicates(IEnumerable<string> tvRoots, ILogger logger)
    {
        var removed = 0;
        var videoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm" };
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var medStrm in Directory.EnumerateFiles(root, "* - [Mediathek Stream].strm", SearchOption.AllDirectories).ToList())
                {
                    var dir = Path.GetDirectoryName(medStrm);
                    if (string.IsNullOrWhiteSpace(dir)) continue;

                    var fileName = Path.GetFileName(medStrm);
                    var strippedStrm = Path.Combine(dir, fileName.Replace(" - [Mediathek Stream].strm", ".strm", StringComparison.OrdinalIgnoreCase));
                    var hasCanonical = File.Exists(strippedStrm);

                    if (!hasCanonical)
                    {
                        var m = SeasonEpisodeRx.Match(fileName);
                        if (m.Success)
                        {
                            var s = int.Parse(m.Groups["s"].Value);
                            var e = int.Parse(m.Groups["e"].Value);
                            var epTag = $"S{s:D2}E{e:D2}";
                            hasCanonical = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                                .Any(f => !string.Equals(f, medStrm, StringComparison.OrdinalIgnoreCase) &&
                                          !f.EndsWith(" - [Mediathek Stream].strm", StringComparison.OrdinalIgnoreCase) &&
                                          (videoExts.Contains(Path.GetExtension(f)) || string.Equals(Path.GetExtension(f), ".strm", StringComparison.OrdinalIgnoreCase)) &&
                                          Path.GetFileName(f).Contains(epTag, StringComparison.OrdinalIgnoreCase));
                        }
                    }

                    if (!hasCanonical) continue;

                    try
                    {
                        File.Delete(medStrm);
                        var nfo = Path.ChangeExtension(medStrm, ".nfo");
                        if (File.Exists(nfo)) File.Delete(nfo);
                        var thumb = Path.ChangeExtension(medStrm, null) + "-thumb.jpg";
                        if (File.Exists(thumb)) File.Delete(thumb);
                        removed++;
                    }
                    catch (IOException ex)
                    {
                        logger.LogDebug(ex, "Could not delete duplicate Mediathek STRM {Path}", medStrm);
                    }
                }
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Could not scan TV root {Root} for Mediathek duplicates", root);
            }
        }

        if (removed > 0)
        {
            logger.LogInformation("Collapsed {Count} duplicate ' - [Mediathek Stream].strm' file(s).", removed);
        }

        return removed;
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
                                if (StripPlaceholderTitleIfHybridNfo(nfo, logger))
                                {
                                    removed++;
                                }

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
