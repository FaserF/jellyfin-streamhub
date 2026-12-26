using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetLibraryHygieneHelper
{
    internal static int RemoveOrphanMovieTrailers(IEnumerable<string> movieRoots, ILogger? logger = null)
    {
        var removed = 0;
        foreach (var root in movieRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var movieDir in Directory.EnumerateDirectories(root))
                {
                    var files = Directory.GetFiles(movieDir);
                    var mediaStems = new HashSet<string>(
                        files.Where(f => !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase) && EpisodeMediaExts.Contains(Path.GetExtension(f)))
                             .Select(Path.GetFileNameWithoutExtension)
                             .OfType<string>(),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var f in files)
                    {
                        var name = Path.GetFileName(f);
                        string? stem = null;
                        if (name.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase))
                            stem = name[..^"-trailer.strm".Length];
                        else if (name.EndsWith("-trailer.nfo", StringComparison.OrdinalIgnoreCase))
                            stem = name[..^"-trailer.nfo".Length];
                        if (stem == null || stem.Length == 0 || mediaStems.Contains(stem)) continue;
                        try { File.Delete(f); removed++; } catch (IOException) { }
                    }
                }
            }
            catch (IOException) { }
        }
        if (removed > 0) logger?.LogInformation("Removed {Count} orphan movie trailer sidecar file(s).", removed);
        return removed;
    }
}
