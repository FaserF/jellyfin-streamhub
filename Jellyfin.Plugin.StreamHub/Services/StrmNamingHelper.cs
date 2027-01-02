using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Tags .strm filenames with release quality and [STRM] markers so Sonarr/Radarr recognize them as
/// 1080p WEB-DL StreamHub streams instead of SDTV, enabling STRM-wins policy enforcement.
/// </summary>
public static class StrmNamingHelper
{
    private static readonly Regex ResolutionTagRegex = new(
        @"(?i)\b(2160p|1080p|720p|480p|4k)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex StrmTagRegex = new(
        @"(?i)\[STRM\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex FilenameTitleTagRegex = new(
        @"(?i)<title>\s*[^<]*(?:\[STRM\]|\[WEBDL|\[Bluray|\[HDTV|\[Dual Audio\]|\[AnimeKai)[^<]*</title>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex TaggedSuffixStripRegex = new(
        @"(?i)(?:\s*\[(?:WEBDL[^\]]*|Bluray[^\]]*|HDTV[^\]]*|Dual Audio|EN|STRM)\])+\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// Returns true if an NFO document's &lt;title&gt; contains release/STRM tags (e.g. written by Jellyfin from a raw filename).
    /// </summary>
    public static bool HasFilenameLikeNfoTitle(string? nfoXml) =>
        !string.IsNullOrWhiteSpace(nfoXml) && FilenameTitleTagRegex.IsMatch(nfoXml);

    private static readonly string[] CompanionSuffixes =
    [
        ".nfo",
        "-thumb.jpg",
        "-thumb.png",
        ".srt",
        ".vtt",
        ".en.srt",
        ".en.vtt",
        ".de.srt",
        ".de.vtt",
        ".ja.srt",
        ".ja.vtt",
    ];

    /// <summary>
    /// Appends idempotent [WEBDL-1080p] / language / [STRM] tags to a .strm base filename (without extension).
    /// </summary>
    public static string BuildTaggedStrmBaseName(string baseName, bool hasDub, bool hasSub = true)
    {
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return baseName;
        }

        var trimmed = baseName.Trim();
        if (StrmTagRegex.IsMatch(trimmed) && ResolutionTagRegex.IsMatch(trimmed))
        {
            return trimmed;
        }

        var tags = new List<string>();
        if (!ResolutionTagRegex.IsMatch(trimmed))
        {
            tags.Add("[WEBDL-1080p]");
        }

        if (hasDub && hasSub && !trimmed.Contains("Dual Audio", StringComparison.OrdinalIgnoreCase))
        {
            tags.Add("[Dual Audio]");
        }
        else if (hasDub && !hasSub && !trimmed.Contains("[EN]", StringComparison.OrdinalIgnoreCase))
        {
            tags.Add("[EN]");
        }

        if (!StrmTagRegex.IsMatch(trimmed))
        {
            tags.Add("[STRM]");
        }

        return tags.Count > 0 ? $"{trimmed} {string.Join(string.Empty, tags)}" : trimmed;
    }

    /// <summary>
    /// Retroactive in-place .strm renaming is ONLY permitted under /data/animekai/ (never /data/tv/
    /// or /data/emby/profiles/) so Jellyfin BaseItem GUIDs and UserData watch states are preserved.
    /// </summary>
    public static bool IsAllowedRetroactiveRenamePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var norm = path.Replace('\\', '/');
        if (norm.Contains("/emby/profiles/", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("[EmbyMovie-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (norm.Contains("/data/tv/", StringComparison.OrdinalIgnoreCase)
            || norm.EndsWith("/data/tv", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("/merged/tv/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return norm.Contains("/data/animekai/", StringComparison.OrdinalIgnoreCase)
            || norm.EndsWith("/data/animekai", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("/animekai/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Retroactively renames untagged .strm files (and matching sibling .nfo/-thumb.jpg/.srt/.vtt)
    /// inside an allowed AnimeKai directory. Trailer files, Emby federated files, /data/tv/, and
    /// already-tagged files are strictly skipped.
    /// </summary>
    public static int EnsureTaggedStrmFilesInDirectory(string dir, bool dryRun = false)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || !IsAllowedRetroactiveRenamePath(dir))
        {
            return 0;
        }

        var renamedCount = 0;
        List<string> strmFiles;
        try
        {
            strmFiles = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories)
                .Where(f =>
                {
                    var name = Path.GetFileName(f);
                    return !name.Equals("trailer.strm", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("-trailer", StringComparison.OrdinalIgnoreCase);
                })
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        foreach (var strmPath in strmFiles)
        {
            var parent = Path.GetDirectoryName(strmPath);
            if (string.IsNullOrEmpty(parent))
            {
                continue;
            }

            if (!IsAllowedRetroactiveRenamePath(strmPath))
            {
                continue;
            }

            var oldBase = Path.GetFileNameWithoutExtension(strmPath);
            if (StrmTagRegex.IsMatch(oldBase) && ResolutionTagRegex.IsMatch(oldBase))
            {
                continue;
            }

            var url = string.Empty;
            try
            {
                url = File.ReadAllText(strmPath).Trim();
            }
            catch (IOException)
            {
                // Keep URL empty if transiently unreadable.
            }

            var isSubOnly = oldBase.Contains("[Japanese (Sub)]", StringComparison.OrdinalIgnoreCase)
                || url.Contains("category=sub", StringComparison.OrdinalIgnoreCase);
            var hasDub = !isSubOnly && (
                oldBase.Contains("[English (Dub)]", StringComparison.OrdinalIgnoreCase)
                || oldBase.Contains("Dual Audio", StringComparison.OrdinalIgnoreCase)
                || url.Contains("category=dub", StringComparison.OrdinalIgnoreCase)
                || url.Contains("/Stream/consumet/", StringComparison.OrdinalIgnoreCase)
                || url.Contains("/StreamHub/DirectStream/", StringComparison.OrdinalIgnoreCase));
            var hasSub = true;

            var newBase = BuildTaggedStrmBaseName(oldBase, hasDub, hasSub);
            if (string.Equals(newBase, oldBase, StringComparison.Ordinal))
            {
                continue;
            }

            var newStrmPath = Path.Combine(parent, $"{newBase}.strm");
            if (File.Exists(newStrmPath))
            {
                continue;
            }

            if (!dryRun)
            {
                try
                {
                    File.Move(strmPath, newStrmPath);
                    MoveCompanionFiles(parent, oldBase, newBase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }

            renamedCount++;
        }

        renamedCount += AdoptOrphanedUntaggedNfosInDirectory(dir, dryRun);
        return renamedCount;
    }

    /// <summary>
    /// Repairs orphaned untagged .nfo files paired with already-tagged .strm files when the tagged .nfo
    /// is missing or has a filename-like &lt;title&gt; (e.g. "[WEBDL-1080p][Dual Audio][STRM]").
    /// </summary>
    public static int AdoptOrphanedUntaggedNfosInDirectory(string dir, bool dryRun = false)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || !IsAllowedRetroactiveRenamePath(dir))
        {
            return 0;
        }

        var fixedCount = 0;
        List<string> taggedStrms;
        try
        {
            taggedStrms = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories)
                .Where(f => StrmTagRegex.IsMatch(Path.GetFileNameWithoutExtension(f)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        foreach (var strmPath in taggedStrms)
        {
            var parent = Path.GetDirectoryName(strmPath);
            if (string.IsNullOrEmpty(parent)) continue;

            var taggedBase = Path.GetFileNameWithoutExtension(strmPath);
            var untaggedBase = TaggedSuffixStripRegex.Replace(taggedBase, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(untaggedBase) || string.Equals(untaggedBase, taggedBase, StringComparison.Ordinal))
            {
                continue;
            }

            var orphanNfo = Path.Combine(parent, $"{untaggedBase}.nfo");
            if (!File.Exists(orphanNfo) || File.Exists(Path.Combine(parent, $"{untaggedBase}.strm")))
            {
                continue;
            }

            var targetNfo = Path.Combine(parent, $"{taggedBase}.nfo");
            try
            {
                var orphanText = File.ReadAllText(orphanNfo);
                if (HasFilenameLikeNfoTitle(orphanText))
                {
                    continue;
                }

                var shouldReplace = !File.Exists(targetNfo) || HasFilenameLikeNfoTitle(File.ReadAllText(targetNfo));
                if (!shouldReplace)
                {
                    continue;
                }

                if (!dryRun)
                {
                    File.Move(orphanNfo, targetNfo, overwrite: true);
                }

                fixedCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }

        return fixedCount;
    }

    private static void MoveCompanionFiles(string parentDir, string oldBase, string newBase)
    {
        foreach (var suffix in CompanionSuffixes)
        {
            var oldCompanion = Path.Combine(parentDir, $"{oldBase}{suffix}");
            if (!File.Exists(oldCompanion))
            {
                continue;
            }

            var newCompanion = Path.Combine(parentDir, $"{newBase}{suffix}");
            if (File.Exists(newCompanion))
            {
                continue;
            }

            try
            {
                File.Move(oldCompanion, newCompanion);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Non-fatal: .strm is already renamed.
            }
        }
    }
}
