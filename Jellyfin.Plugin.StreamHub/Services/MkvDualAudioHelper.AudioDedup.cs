using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class MkvDualAudioHelper
{
    private static readonly Regex BandwidthRegex = new(@"BANDWIDTH=(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Md5OutputRegex = new(@"MD5=([0-9a-fA-F]{32})", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex ExtInfRegex = new(@"^#EXTINF:([0-9]+(?:\.[0-9]+)?),", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    internal static double? ParseHlsPlaylistDurationSeconds(string playlistBody)
    {
        if (string.IsNullOrWhiteSpace(playlistBody))
        {
            return null;
        }

        double total = 0;
        var count = 0;
        foreach (var raw in playlistBody.Split('\n'))
        {
            var m = ExtInfRegex.Match(raw.Trim());
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) && sec > 0)
            {
                total += sec;
                count++;
            }
        }

        return count >= 1 && total > 0 ? total : null;
    }

    internal static async Task<double?> ComputeHlsPlaylistDurationSecondsAsync(
        HttpClient http,
        string masterOrVariantUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var body = await http.GetStringAsync(masterOrVariantUrl, cts.Token).ConfigureAwait(false);
            var bestVariant = SelectBestVariantUrl(masterOrVariantUrl, body);
            if (!string.IsNullOrWhiteSpace(bestVariant))
            {
                body = await http.GetStringAsync(bestVariant, cts.Token).ConfigureAwait(false);
            }

            return ParseHlsPlaylistDurationSeconds(body);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static bool IsAltAudioDurationCompatible(double? primarySeconds, double? altSeconds, double maxDeltaSeconds = 2.5)
    {
        if (primarySeconds is not > 10 || altSeconds is not > 10)
        {
            return true;
        }

        return Math.Abs(primarySeconds.Value - altSeconds.Value) <= maxDeltaSeconds;
    }

    internal static bool AreAudioTrackHashesIdentical(string? primaryHash, string? altHash) =>
        !string.IsNullOrWhiteSpace(primaryHash)
        && !string.IsNullOrWhiteSpace(altHash)
        && string.Equals(primaryHash.Trim(), altHash.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static string? SelectBestVariantUrl(string masterUrl, string playlistBody)
    {
        if (!playlistBody.Contains("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? bestRef = null;
        long bestBw = -1;
        var expectUri = false;
        long currentBw = 0;
        foreach (var raw in playlistBody.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
            {
                var m = BandwidthRegex.Match(line);
                currentBw = m.Success && long.TryParse(m.Groups[1].Value, out var val) ? val : 0;
                expectUri = true;
                continue;
            }

            if (expectUri && !line.StartsWith('#'))
            {
                if (currentBw >= bestBw)
                {
                    bestBw = currentBw;
                    bestRef = line;
                }

                expectUri = false;
            }
        }

        if (string.IsNullOrWhiteSpace(bestRef))
        {
            return null;
        }

        return Uri.TryCreate(bestRef, UriKind.Absolute, out var abs)
            ? abs.ToString()
            : new Uri(new Uri(masterUrl), bestRef).ToString();
    }

    internal static string? SelectProbeSegmentUrl(string baseUrl, string playlistBody)
    {
        var segs = playlistBody
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith('#'))
            .ToList();
        if (segs.Count == 0)
        {
            return null;
        }

        var chosen = segs.Count >= 3 ? segs[2] : segs[0];
        return Uri.TryCreate(chosen, UriKind.Absolute, out var abs)
            ? abs.ToString()
            : new Uri(new Uri(baseUrl), chosen).ToString();
    }

    internal static async Task<string?> ComputeFirstAudioSegmentHashAsync(
        HttpClient http,
        string masterOrVariantUrl,
        CancellationToken cancellationToken)
    {
        const int maxProbeSegmentBytes = 4 * 1024 * 1024;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));

            var body = await http.GetStringAsync(masterOrVariantUrl, cts.Token).ConfigureAwait(false);
            var activeUrl = masterOrVariantUrl;
            var bestVariant = SelectBestVariantUrl(masterOrVariantUrl, body);
            if (!string.IsNullOrWhiteSpace(bestVariant))
            {
                activeUrl = bestVariant;
                body = await http.GetStringAsync(activeUrl, cts.Token).ConfigureAwait(false);
            }

            var segUrl = SelectProbeSegmentUrl(activeUrl, body);
            if (string.IsNullOrWhiteSpace(segUrl))
            {
                return null;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, segUrl);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[16384];
            while (ms.Length < maxProbeSegmentBytes)
            {
                var toRead = (int)Math.Min(buf.Length, maxProbeSegmentBytes - ms.Length);
                var n = await stream.ReadAsync(buf.AsMemory(0, toRead), cts.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                ms.Write(buf, 0, n);
            }

            if (ms.Length < 1024)
            {
                return null;
            }

            return await ComputeSegmentAudioMd5Async(ms.ToArray(), cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    internal static async Task<string?> ComputeSegmentAudioMd5Async(byte[] segmentBytes, CancellationToken cancellationToken)
    {
        if (segmentBytes is null || segmentBytes.Length == 0)
        {
            return null;
        }

        var ffmpegPath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg") ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : "ffmpeg";
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-nostdin", "-v", "error", "-i", "pipe:0", "-map", "0:a:0", "-c", "copy", "-f", "md5", "-" })
        {
            psi.ArgumentList.Add(arg);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return null;
        }

        try
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await proc.StandardInput.BaseStream.WriteAsync(segmentBytes, cts.Token).ConfigureAwait(false);
                await proc.StandardInput.BaseStream.FlushAsync(cts.Token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // ffmpeg may close stdin early on truncated input; inspect stdout below.
            }
            finally
            {
                proc.StandardInput.Close();
            }

            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            var m = Md5OutputRegex.Match(stdout);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is OperationCanceledException or IOException or InvalidOperationException or Win32Exception)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
            return null;
        }
    }
}
