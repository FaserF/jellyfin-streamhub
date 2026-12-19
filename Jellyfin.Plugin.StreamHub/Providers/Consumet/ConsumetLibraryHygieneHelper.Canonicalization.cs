using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetLibraryHygieneHelper
{
    private static readonly Regex CanonicalEpisodeNameRx = new(@"^.+ - S(?<s>\d{2})E(?<e>\d{2,4})(?: - |$)", RegexOptions.Compiled);
    private static readonly Regex YearSuffixRx = new(@"\s*\((?<year>19\d{2}|20\d{2})\)\s*$", RegexOptions.Compiled);
    private static readonly Regex CanonicalTitleRx = new(@" - S\d{2}E\d{2,4} - (?:(?:\d{2,4}) - )?(?<title>[^\[\r\n]+?)(?:\s*\[.*)?$", RegexOptions.Compiled);
    private static readonly Regex ReleaseCutRx = new(@"\s+(?:1080p|720p|2160p|4k|web|webrip|web-dl|hidive|bluray|bd|x264|x265|hevc|h\.?264|h\.?265|avc|aac|ddp|dual|esub|dub|jpn|ja|en|\[|\()", RegexOptions.IgnoreCase | RegexOptions.Compiled);


    private static bool IsEpisodeMediaExtension(string ext) =>
        ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".avi", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".ts", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".webm", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".strm", StringComparison.OrdinalIgnoreCase);

    private static string SanitizeEpisodeFileSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(c => invalid.Contains(c) ? ' ' : c).ToArray());
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim(' ', '.', '-');
        return cleaned;
    }

    private static string EscapeXmlText(string? value) =>
        (value ?? string.Empty)
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static void MoveEpisodeSidecars(string sourceMediaFile, string destMediaFile, ILogger logger)
    {
        var srcDir = Path.GetDirectoryName(sourceMediaFile);
        var dstDir = Path.GetDirectoryName(destMediaFile);
        if (string.IsNullOrEmpty(srcDir) || string.IsNullOrEmpty(dstDir))
        {
            return;
        }

        var oldBase = Path.GetFileNameWithoutExtension(sourceMediaFile);
        var newBase = Path.GetFileNameWithoutExtension(destMediaFile);
        foreach (var suffix in new[] { ".nfo", "-thumb.jpg", "-poster.jpg", ".jpg", ".png" })
        {
            var src = Path.Combine(srcDir, oldBase + suffix);
            if (!File.Exists(src))
            {
                continue;
            }

            var dst = Path.Combine(dstDir, newBase + suffix);
            try
            {
                if (File.Exists(dst))
                {
                    File.Delete(src);
                    continue;
                }

                File.Move(src, dst);
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Could not move episode sidecar {Src} -> {Dest}", src, dst);
            }
        }
    }

    private static string? ExtractEpisodeTitle(string fileBase, Match seasonEpisodeMatch, string showName)
    {
        var canonical = CanonicalTitleRx.Match(fileBase);
        if (canonical.Success)
        {
            var cTitle = SanitizeEpisodeFileSegment(canonical.Groups["title"].Value);
            if (!string.IsNullOrWhiteSpace(cTitle) && !string.Equals(cTitle, showName, StringComparison.OrdinalIgnoreCase))
            {
                return cTitle;
            }
        }

        var rest = fileBase[(seasonEpisodeMatch.Index + seasonEpisodeMatch.Length)..];
        rest = Regex.Replace(rest, @"[._]+", " ").Trim(' ', '-', '.');
        var cut = ReleaseCutRx.Match(rest);
        if (cut.Success)
        {
            rest = rest[..cut.Index];
        }

        rest = SanitizeEpisodeFileSegment(Regex.Replace(rest, @"[\[\]\(\)]", " "));
        return string.IsNullOrWhiteSpace(rest) || string.Equals(rest, showName, StringComparison.OrdinalIgnoreCase) ? null : rest;
    }

    private static void EnsureMinimalEpisodeNfo(string mediaFile, string showName, ILogger logger)
    {
        var fileBase = Path.GetFileNameWithoutExtension(mediaFile);
        var nfoPath = Path.ChangeExtension(mediaFile, ".nfo");
        if (File.Exists(nfoPath) && !IsBrokenEpisodeNfo(nfoPath))
        {
            return;
        }

        var seasonDir = Path.GetDirectoryName(mediaFile);
        var seasonFolder = string.IsNullOrEmpty(seasonDir) ? null : Path.GetFileName(seasonDir);
        var seasonFolderMatch = seasonFolder is null ? Match.Empty : Regex.Match(seasonFolder, @"^Season\s+(?<num>\d{1,3})$", RegexOptions.IgnoreCase);
        var emission = SeasonEpisodeRx.Match(fileBase);
        if (!emission.Success)
        {
            return;
        }

        var season = seasonFolderMatch.Success
            ? int.Parse(seasonFolderMatch.Groups["num"].Value)
            : int.Parse(emission.Groups["s"].Value);
        var episode = int.Parse(emission.Groups["e"].Value);
        var title = ExtractEpisodeTitle(fileBase, emission, showName) ?? $"Episode {episode}";
        var xml = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n" +
                  "<episodedetails>\n" +
                  $"  <title>{EscapeXmlText(title)}</title>\n" +
                  $"  <showtitle>{EscapeXmlText(showName)}</showtitle>\n" +
                  $"  <season>{season}</season>\n" +
                  $"  <episode>{episode}</episode>\n" +
                  "</episodedetails>\n";
        try
        {
            File.WriteAllText(nfoPath, xml);
            logger.LogInformation("Wrote minimal episode NFO {Nfo} (S{Season:D2}E{Episode:D2}: {Title})", nfoPath, season, episode, title);
        }
        catch (IOException ex)
        {
            logger.LogDebug(ex, "Could not write minimal episode NFO {Nfo}", nfoPath);
        }
    }

    internal static int RelocateRootLevelSeasonEpisodes(IEnumerable<string> tvRoots, ILogger logger)
    {
        var moved = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    var showName = Path.GetFileName(showDir);
                    if (Regex.IsMatch(showName, @"^Season\s+\d{1,3}$", RegexOptions.IgnoreCase))
                    {
                        continue;
                    }

                    foreach (var file in Directory.EnumerateFiles(showDir, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        var ext = Path.GetExtension(file);
                        if (!IsEpisodeMediaExtension(ext))
                        {
                            continue;
                        }

                        var fileBase = Path.GetFileNameWithoutExtension(file);
                        if (fileBase.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase) ||
                            fileBase.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var match = SeasonEpisodeRx.Match(fileBase);
                        if (!match.Success)
                        {
                            continue;
                        }

                        var season = int.Parse(match.Groups["s"].Value);
                        var seasonDir = Path.Combine(showDir, $"Season {season:D2}");
                        var dest = Path.Combine(seasonDir, Path.GetFileName(file));
                        if (File.Exists(dest))
                        {
                            continue;
                        }

                        try
                        {
                            Directory.CreateDirectory(seasonDir);
                            File.Move(file, dest);
                            MoveEpisodeSidecars(file, dest, logger);
                            moved++;
                            logger.LogInformation("Relocated root-level episode {Src} -> {Dest}", file, dest);
                        }
                        catch (IOException ex)
                        {
                            logger.LogDebug(ex, "Could not relocate root-level episode {File}", file);
                        }
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient mount error
            }
        }

        return moved;
    }

    internal static int CanonicalizeReleaseEpisodeFileNames(IEnumerable<string> tvRoots, ILogger logger)
    {
        var renamed = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    var folderName = Path.GetFileName(showDir);
                    var yearMatch = YearSuffixRx.Match(folderName);
                    var year = yearMatch.Success ? yearMatch.Groups["year"].Value : null;
                    var showName = (yearMatch.Success ? folderName[..yearMatch.Index] : folderName).Trim();
                    if (string.IsNullOrWhiteSpace(showName))
                    {
                        continue;
                    }

                    foreach (var seasonDir in Directory.EnumerateDirectories(showDir, "Season *"))
                    {
                        if (!Regex.IsMatch(Path.GetFileName(seasonDir), @"^Season\s+\d{1,3}$", RegexOptions.IgnoreCase))
                        {
                            continue;
                        }

                        foreach (var file in Directory.EnumerateFiles(seasonDir, "*.*", SearchOption.TopDirectoryOnly))
                        {
                            var ext = Path.GetExtension(file);
                            if (!IsEpisodeMediaExtension(ext))
                            {
                                continue;
                            }

                            var fileBase = Path.GetFileNameWithoutExtension(file);
                            if (fileBase.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase) ||
                                fileBase.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            var isCanonical = CanonicalEpisodeNameRx.IsMatch(fileBase);
                            if (isCanonical)
                            {
                                EnsureMinimalEpisodeNfo(file, showName, logger);
                                continue;
                            }

                            var match = SeasonEpisodeRx.Match(fileBase);
                            if (!match.Success)
                            {
                                continue;
                            }

                            var season = int.Parse(match.Groups["s"].Value);
                            var episode = int.Parse(match.Groups["e"].Value);
                            var epTitle = ExtractEpisodeTitle(fileBase, match, showName);
                            var prefix = year is null ? showName : $"{showName} ({year})";
                            var newBase = $"{prefix} - S{season:D2}E{episode:D2}";
                            if (!string.IsNullOrWhiteSpace(epTitle))
                            {
                                newBase += $" - {epTitle}";
                            }

                            newBase = SanitizeEpisodeFileSegment(newBase);
                            var dest = Path.Combine(seasonDir, newBase + ext);
                            if (string.Equals(dest, file, StringComparison.OrdinalIgnoreCase))
                            {
                                EnsureMinimalEpisodeNfo(file, showName, logger);
                                continue;
                            }

                            if (File.Exists(dest))
                            {
                                logger.LogInformation("Skipping canonical rename of {File}: destination {Dest} already exists.", file, dest);
                                continue;
                            }

                            try
                            {
                                File.Move(file, dest);
                                MoveEpisodeSidecars(file, dest, logger);
                                EnsureMinimalEpisodeNfo(dest, showName, logger);
                                renamed++;
                                logger.LogInformation("Canonicalized release episode filename {Src} -> {Dest}", file, dest);
                            }
                            catch (IOException ex)
                            {
                                logger.LogDebug(ex, "Could not canonicalize release episode {File}", file);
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

        return renamed;
    }
}
