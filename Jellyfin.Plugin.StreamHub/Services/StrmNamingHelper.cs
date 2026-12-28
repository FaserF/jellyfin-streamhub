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
    /// Retroactively renames untagged .strm files (and matching sibling .nfo/-thumb.jpg/.srt/.vtt)
    /// inside a series or movie directory. Trailer files and already-tagged files are skipped.
    /// </summary>
    public static int EnsureTaggedStrmFilesInDirectory(string dir, bool dryRun = false)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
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

        return renamedCount;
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
