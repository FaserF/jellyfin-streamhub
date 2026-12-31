using Jellyfin.Plugin.StreamHub.Services;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetLibraryHygieneHelper
{
    private static readonly Regex StreamIdRx = new(@"/(?:ConsumetHls|consumet)/(?<prov>[^/]+)/(?<id>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SpecialPrefixRx = new(@"^.*?[sS]\d{1,2}[eE]\d{1,4}\s*[-_.]*\s*", RegexOptions.Compiled);
    private static readonly Regex ReleaseBracketRx = new(@"\[[^\]]*\]|\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex EpTitleFromNameRx = new(@"[sS]\d{1,2}[eE]\d{1,4}\s*-\s*(?:\d+\s*-\s*)?(?<title>[^\[(\n]+)", RegexOptions.Compiled);
    private static readonly HashSet<string> EpisodeMediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".webm", ".strm"
    };
    private static readonly HashSet<string> LocalVideoOnlyExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".webm"
    };

    private static string NormalizeSpecialTitle(string fileName, string? showName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var afterPrefix = SpecialPrefixRx.Replace(stem, string.Empty);
        var afterPrefixClean = Regex.Replace(ReleaseBracketRx.Replace(afterPrefix, " ").ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);
        stem = afterPrefixClean.Length >= 4
            ? afterPrefix
            : Regex.Replace(stem, @"\s*[-_.]*\s*[sS]\d{1,2}[eE]\d{1,4}\b.*$", string.Empty);
        stem = ReleaseBracketRx.Replace(stem, " ");
        if (!string.IsNullOrWhiteSpace(showName))
        {
            var esc = Regex.Escape(showName.Trim());
            stem = Regex.Replace(stem, $@"^{esc}\s*[-:–—]*\s*", string.Empty, RegexOptions.IgnoreCase);
            stem = Regex.Replace(stem, $@"\b{esc}\b", " ", RegexOptions.IgnoreCase);
        }

        // Strip trailing episode tags and generic movie markers so BD MKVs match STRM titles.
        stem = Regex.Replace(stem, @"\s*[-_.]*\s*[sS]\d{1,2}[eE]\d{1,4}\b.*$", string.Empty);
        var norm = Regex.Replace(stem.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);
        return norm.Replace("themovie", string.Empty, StringComparison.Ordinal);
    }

    internal static string? ExtractStreamIdentity(string strmPath)
    {
        try
        {
            var content = File.ReadAllText(strmPath).Trim();
            var m = StreamIdRx.Match(content);
            return m.Success ? $"{m.Groups["prov"].Value.ToLowerInvariant()}:{m.Groups["id"].Value}" : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void DeleteWithSidecars(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var nfo = Path.ChangeExtension(path, ".nfo");
        try { if (File.Exists(nfo)) File.Delete(nfo); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var thumb = Path.ChangeExtension(path, null) + "-thumb.jpg";
        try { if (File.Exists(thumb)) File.Delete(thumb); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static int CollapseDuplicateSpecialStrms(string specialsDir, string? showName, ILogger? logger = null)
    {
        if (!Directory.Exists(specialsDir)) return 0;
        var allFiles = Directory.GetFiles(specialsDir);
        var localTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in allFiles.Where(f => LocalVideoOnlyExts.Contains(Path.GetExtension(f))))
        {
            var nt = NormalizeSpecialTitle(Path.GetFileName(f), showName);
            if (nt.Length >= 4) localTitles.Add(nt);
        }

        var strms = allFiles.Where(f => f.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase)).ToList();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removed = 0;

        foreach (var strm in strms.OrderByDescending(CanonicalTvRootHelper.GetEpisodeFilePriority).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var nt = NormalizeSpecialTitle(Path.GetFileName(strm), showName);
            var sid = ExtractStreamIdentity(strm);
            var isDupLocal = nt.Length >= 4 && (localTitles.Contains(nt) ||
                (nt.Length >= 8 && localTitles.Any(lt => lt.Length >= 8 && (lt.Contains(nt, StringComparison.Ordinal) || nt.Contains(lt, StringComparison.Ordinal)))));
            var isDupId = !string.IsNullOrWhiteSpace(sid) && !seenIds.Add(sid);
            var isDupTitle = nt.Length >= 4 && !seenTitles.Add(nt);
            if (isDupLocal || isDupId || isDupTitle)
            {
                DeleteWithSidecars(strm);
                removed++;
                logger?.LogInformation("Removed duplicate special STRM {Path} (local={Local}, id={Id}, title={Title})", strm, isDupLocal, isDupId, isDupTitle);
            }
        }

        return removed;
    }

    internal static int RemoveOrphanEpisodeSidecars(IEnumerable<string> tvRoots, ILogger? logger = null)
    {
        var removed = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    foreach (var seasonDir in Directory.EnumerateDirectories(showDir).Where(IsSeasonOrSpecialsDir))
                    {
                        var mediaStems = new HashSet<string>(
                            Directory.EnumerateFiles(seasonDir).Where(f => EpisodeMediaExts.Contains(Path.GetExtension(f))).Select(Path.GetFileNameWithoutExtension).OfType<string>(),
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var file in Directory.EnumerateFiles(seasonDir))
                        {
                            var name = Path.GetFileName(file);
                            string? stem = null;
                            if (name.EndsWith(".nfo", StringComparison.OrdinalIgnoreCase) && !name.Equals("season.nfo", StringComparison.OrdinalIgnoreCase) && !name.Equals("tvshow.nfo", StringComparison.OrdinalIgnoreCase))
                                stem = Path.GetFileNameWithoutExtension(name);
                            else if (name.EndsWith("-thumb.jpg", StringComparison.OrdinalIgnoreCase))
                                stem = name[..^"-thumb.jpg".Length];
                            if (stem == null || mediaStems.Contains(stem)) continue;
                            try
                            {
                                File.Delete(file);
                                removed++;
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                logger?.LogDebug(ex, "Skipped orphan sidecar {File} due to I/O or permission error.", file);
                            }
                        }
                    }
                }
            }
            catch (IOException) { }
        }

        if (removed > 0) logger?.LogInformation("Removed {Count} orphan episode sidecar file(s) (.nfo/-thumb.jpg).", removed);
        return removed;
    }

    private static bool IsSeasonOrSpecialsDir(string dirPath)
    {
        var name = Path.GetFileName(dirPath);
        return name.StartsWith("Season ", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Specials", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Special", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractEpisodeTitleHint(string fileName)
    {
        var m = EpTitleFromNameRx.Match(Path.GetFileNameWithoutExtension(fileName));
        if (!m.Success) return null;
        var t = m.Groups["title"].Value.Trim(' ', '-', '_', '.');
        return t.Length >= 2 ? t : null;
    }

    internal static int RepairStubEpisodeNfos(IEnumerable<string> tvRoots, ILogger? logger = null)
    {
        var repaired = 0;
        foreach (var root in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var showDir in Directory.EnumerateDirectories(root))
                {
                    var showName = Path.GetFileName(showDir);
                    foreach (var seasonDir in Directory.EnumerateDirectories(showDir).Where(IsSeasonOrSpecialsDir))
                        repaired += RepairStubNfosInDir(seasonDir, showName);
                }
            }
            catch (IOException) { }
        }
        if (repaired > 0) logger?.LogInformation("Repaired {Count} stub episode NFO file(s).", repaired);
        return repaired;
    }

    private static int RepairStubNfosInDir(string seasonDir, string showName)
    {
        var repaired = 0;
        var mediaStems = new HashSet<string>(Directory.EnumerateFiles(seasonDir).Where(f => EpisodeMediaExts.Contains(Path.GetExtension(f))).Select(Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var nfo in Directory.EnumerateFiles(seasonDir, "*.nfo", SearchOption.TopDirectoryOnly))
        {
            var fn = Path.GetFileName(nfo);
            if (fn.Equals("season.nfo", StringComparison.OrdinalIgnoreCase) || fn.Equals("tvshow.nfo", StringComparison.OrdinalIgnoreCase)) continue;
            if (!mediaStems.Contains(Path.GetFileNameWithoutExtension(fn))) continue;
            var m = SeasonEpisodeRx.Match(fn);
            if (!m.Success) continue;
            var s = int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture);
            var e = int.Parse(m.Groups["e"].Value, CultureInfo.InvariantCulture);
            var xml = File.ReadAllText(nfo);
            if (!xml.Contains("<episodedetails>", StringComparison.OrdinalIgnoreCase)) continue;
            var hasS = Regex.IsMatch(xml, @"<season>\s*\d+\s*</season>", RegexOptions.IgnoreCase);
            var hasE = Regex.IsMatch(xml, @"<episode>\s*\d+\s*</episode>", RegexOptions.IgnoreCase);
            var tm = Regex.Match(xml, @"<title>(?<t>[^<]*)</title>", RegexOptions.IgnoreCase);
            var ct = tm.Success ? tm.Groups["t"].Value.Trim() : string.Empty;
            var badTitle = string.IsNullOrWhiteSpace(ct) || ct.Equals(showName, StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(ct, @"\.[sS]\d{1,2}[eE]\d{1,4}$");
            if (hasS && hasE && !badTitle) continue;
            var upd = xml;
            if (badTitle) { var hint = ExtractEpisodeTitleHint(fn); if (hint != null && tm.Success) upd = upd.Replace(tm.Value, $"<title>{System.Security.SecurityElement.Escape(hint)}</title>"); }
            var inj = (hasE ? "" : $"  <episode>{e}</episode>\n") + (hasS ? "" : $"  <season>{s}</season>\n");
            if (inj.Length > 0) upd = upd.Replace("</episodedetails>", inj + "</episodedetails>");
            upd = Regex.Replace(upd, @"<lockdata>\s*true\s*</lockdata>", "<lockdata>false</lockdata>", RegexOptions.IgnoreCase);
            if (!string.Equals(upd, xml, StringComparison.Ordinal)) { File.WriteAllText(nfo, upd); repaired++; }
        }
        return repaired;
    }
}
