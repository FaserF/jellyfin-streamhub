using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MediaBrowser.Common.Api;

using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public static class MusicPaths
{
    // One path segment from catalog text: no separators or control characters, no "." or "..", and short enough
    // in bytes for any file system (a name of 80 four-byte characters would pass 255).
    public static string Part(string text)
    {
        var s = Regex.Replace(text, @"[\\/:*?""<>|\x00-\x1f\x7f]", "_", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        if (s.Length > 80) s = s[..80];
        while (Encoding.UTF8.GetByteCount(s) > 180) s = s[..^1];
        if (s.Length > 0 && char.IsHighSurrogate(s[^1])) s = s[..^1];
        // Trimmed after shortening, which can leave a space or a dot at the end.
        s = s.TrimEnd().TrimEnd('.').TrimEnd();
        return s is "" or "." or ".." ? "_" : s;
    }

    // The configured folder, or null when saving is off or the path is not absolute.
    public static string? Root(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text.Trim())) return null;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(text.Trim()));
    }

    // A second edition of an album (clean and explicit share title and year) gets the end of its id added.
    public static string Album(string root, MusicRelease release, bool edition = false)
    {
        var artist = Part(release.Artists.FirstOrDefault()?.Name ?? "Unknown artist");
        var album = Part((release.Date is { } date ? $"{release.Title} ({date.Year})" : release.Title) + (edition ? $" [{release.Id[^Math.Min(6, release.Id.Length)..]}]" : ""));
        return Inside(root, Path.Combine(root, artist, album));
    }

    public static string Track(string albumFolder, MusicTrack track, bool discs)
        => Inside(albumFolder, Path.Combine(albumFolder, (discs ? $"{track.Disc ?? 1}-" : "") + $"{track.Number ?? 0:00} {Part(track.Title)}.flac"));

    // A folder below the library root that is a link could lead anywhere, for example a share another account can
    // write to pointing at Jellyfin's own data. The root itself may be a link the administrator chose.
    public static void RefuseLinks(string root, string path)
    {
        var relative = Path.GetRelativePath(root, Inside(root, path));
        var current = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null)
                throw new ProviderException("The music library folder holds a link where StreamHub saves; it will not write through it.");
        }
    }

    // Temporary files get a fresh unguessable name, so nobody can put a link there in advance.
    public static string Temporary(string path) => Path.Combine(Path.GetDirectoryName(path)!, ".StreamHub-" + Guid.NewGuid().ToString("N") + ".part");

    private static string Inside(string root, string path)
    {
        var full = Path.GetFullPath(path);
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : throw new ProviderException("Unsafe music file name.");
    }
}

