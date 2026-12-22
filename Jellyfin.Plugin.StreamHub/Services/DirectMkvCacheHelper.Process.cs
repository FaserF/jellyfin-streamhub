using System.Diagnostics;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectMkvCacheHelper
{
    private static Process? StartFfmpeg(string ffmpegPath, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        return Process.Start(psi);
    }

    private static void KillProcess(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // already exited
        }
    }

    private static string SanitizeKey(string cacheKey) =>
        cacheKey.Replace('/', '_').Replace('\\', '_').Replace(' ', '_').Replace(':', '_');
}
