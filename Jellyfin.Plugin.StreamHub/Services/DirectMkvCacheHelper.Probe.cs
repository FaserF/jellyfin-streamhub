using System.Diagnostics;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectMkvCacheHelper
{
    private static readonly HttpClient PreflightHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3
    })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    /// <summary>
    /// Checks the first HLS media segment (bytes 0-1023) before spawning ffmpeg so dead CDNs fail fast.
    /// Returns true for non-HLS URLs or reachable segments; returns false on 403/429/5xx/empty/challenge/timeout.
    /// </summary>
    internal static async Task<bool> PreflightHlsFirstSegmentAsync(
        Playback ticket,
        ILogger? logger,
        CancellationToken cancellationToken,
        HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(ticket.Url) || !ticket.Url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(ticket.Url, UriKind.Absolute, out var playlistUri))
        {
            return true;
        }

        var client = httpClient ?? PreflightHttpClient;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var currentUri = playlistUri;
            for (var hop = 0; hop < 2; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
                if (!string.IsNullOrWhiteSpace(ticket.Secret))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", ticket.Secret);
                }

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
                var status = (int)resp.StatusCode;
                if (status is 403 or 429 or >= 500)
                {
                    logger?.LogWarning("HLS preflight rejected playlist {Host} with HTTP {Status}", currentUri.Host, status);
                    return false;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    return false;
                }

                var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(body) || body.TrimStart().StartsWith('<'))
                {
                    logger?.LogWarning("HLS preflight rejected empty/HTML playlist from {Host}", currentUri.Host);
                    return false;
                }

                var next = Hls.FirstMediaUri(body, currentUri);
                if (next is null)
                {
                    return false;
                }

                if (next.AbsolutePath.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    currentUri = next;
                    continue;
                }

                using var segReq = new HttpRequestMessage(HttpMethod.Get, next);
                segReq.Headers.TryAddWithoutValidation("Range", "bytes=0-1023");
                if (!string.IsNullOrWhiteSpace(ticket.Secret))
                {
                    segReq.Headers.TryAddWithoutValidation("User-Agent", ticket.Secret);
                }

                using var segResp = await client.SendAsync(segReq, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                var segStatus = (int)segResp.StatusCode;
                if (segStatus is 403 or 429 or >= 500 || !segResp.IsSuccessStatusCode)
                {
                    logger?.LogWarning("HLS preflight rejected first segment {Host} with HTTP {Status}", next.Host, segStatus);
                    return false;
                }

                return true;
            }

            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("HLS preflight failed for {Host}: {Msg}", playlistUri.Host, ex.Message);
            return false;
        }
    }

    internal readonly record struct DualAudioSyncDecision(bool UseDubVideo, bool IncludeAltAudio, double? SubDurationSec, double? DubDurationSec);

    private const double MaxDualAudioDurationDeltaSeconds = 0.50;
    internal const double DefaultMinEpisodeDurationSeconds = 120.0;
    internal const double DefaultMinMovieDurationSeconds = 600.0;

    internal static double ResolveMinimumValidDurationSeconds(int? expectedDurationSeconds, bool isMovie = false)
    {
        if (expectedDurationSeconds is > 0)
        {
            if (expectedDurationSeconds.Value >= 300)
            {
                return Math.Max(180.0, expectedDurationSeconds.Value * 0.40);
            }

            if (expectedDurationSeconds.Value >= 60)
            {
                return Math.Max(30.0, expectedDurationSeconds.Value * 0.50);
            }

            return Math.Max(10.0, expectedDurationSeconds.Value * 0.50);
        }

        return isMovie ? DefaultMinMovieDurationSeconds : DefaultMinEpisodeDurationSeconds;
    }

    internal static bool IsDurationValidForContent(double? probedSeconds, int? expectedDurationSeconds, bool isMovie = false)
    {
        if (!probedSeconds.HasValue)
        {
            // Missing/timed-out probe cannot reject pre-remux; post-remux MKV validation enforces the floor.
            return true;
        }

        if (probedSeconds.Value <= 0 || !double.IsFinite(probedSeconds.Value))
        {
            return false;
        }

        return probedSeconds.Value >= ResolveMinimumValidDurationSeconds(expectedDurationSeconds, isMovie);
    }

    internal static double? ParseProbeDurationSeconds(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return null;
        }

        double? formatDur = null;
        double? videoDur = null;
        double? anyStreamDur = null;
        var currentCodecType = string.Empty;
        var inStream = false;

        foreach (var rawLine in rawOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Equals("[STREAM]", StringComparison.OrdinalIgnoreCase))
            {
                inStream = true;
                currentCodecType = string.Empty;
                continue;
            }

            if (line.Equals("[/STREAM]", StringComparison.OrdinalIgnoreCase))
            {
                inStream = false;
                currentCodecType = string.Empty;
                continue;
            }

            if (line.Equals("[FORMAT]", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("[/FORMAT]", StringComparison.OrdinalIgnoreCase))
            {
                inStream = false;
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim();
            if (inStream && key.Equals("codec_type", StringComparison.OrdinalIgnoreCase))
            {
                currentCodecType = val;
                continue;
            }

            if (!key.Equals("duration", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dur) ||
                dur <= 0.0 || !double.IsFinite(dur))
            {
                continue;
            }

            if (inStream)
            {
                if (currentCodecType.Equals("video", StringComparison.OrdinalIgnoreCase))
                {
                    videoDur = videoDur.HasValue ? Math.Max(videoDur.Value, dur) : dur;
                }
                else
                {
                    anyStreamDur = anyStreamDur.HasValue ? Math.Max(anyStreamDur.Value, dur) : dur;
                }
            }
            else
            {
                formatDur = formatDur.HasValue ? Math.Max(formatDur.Value, dur) : dur;
            }
        }

        // Prefer video/format duration; also handle bare single-number outputs.
        if (formatDur.HasValue)
        {
            return videoDur.HasValue ? Math.Min(formatDur.Value, videoDur.Value) : formatDur.Value;
        }

        if (videoDur.HasValue)
        {
            return videoDur.Value;
        }

        if (anyStreamDur.HasValue)
        {
            return anyStreamDur.Value;
        }

        var trimmed = rawOutput.Trim();
        return double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bareDur) &&
            bareDur > 0.0 && double.IsFinite(bareDur)
            ? bareDur
            : null;
    }

    internal static async Task<double?> ProbeDurationSecondsAsync(
        string url,
        string userAgent,
        ILogger? logger,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null,
        TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var effectiveTimeout = timeout is { TotalSeconds: > 0 } ? timeout.Value : TimeSpan.FromSeconds(12);
        var rwTimeoutMicros = Math.Max(1_000_000L, (long)(effectiveTimeout.TotalMilliseconds * 1000.0));
        var ffprobePath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffprobe") ? "/usr/lib/jellyfin-ffmpeg/ffprobe" : "ffprobe";
        var psi = new ProcessStartInfo
        {
            FileName = ffprobePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-user_agent");
        psi.ArgumentList.Add(userAgent ?? string.Empty);
        if (headers is { Count: > 0 })
        {
            var headerLines = headers
                .Where(kv => !string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                .Select(kv => $"{kv.Key}: {kv.Value}\r\n");
            var headerBlock = string.Concat(headerLines);
            if (!string.IsNullOrEmpty(headerBlock))
            {
                psi.ArgumentList.Add("-headers");
                psi.ArgumentList.Add(headerBlock);
            }
        }
        psi.ArgumentList.Add("-rw_timeout");
        psi.ArgumentList.Add(rwTimeoutMicros.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-show_entries");
        psi.ArgumentList.Add("format=duration:stream=codec_type,duration");
        psi.ArgumentList.Add("-of");
        psi.ArgumentList.Add("default=noprint_wrappers=0");
        psi.ArgumentList.Add(url);

        Process? proc = null;
        try
        {
            proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(effectiveTimeout);
            var outputTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var raw = await outputTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return ParseProbeDurationSeconds(raw);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (proc is not null) KillProcess(proc);
            logger?.LogDebug(ex, "ffprobe duration check failed for DirectStream URL");
        }
        catch (OperationCanceledException)
        {
            if (proc is not null) KillProcess(proc);
            throw;
        }
        finally
        {
            if (proc is not null)
            {
                KillProcess(proc);
                proc.Dispose();
            }
        }

        return null;
    }

    internal static DualAudioSyncDecision EvaluateDualAudioSync(
        double? subDurationSec,
        double? dubDurationSec,
        bool preferEng,
        int? expectedDurationSeconds = null,
        bool isMovie = false)
    {
        var subValid = IsDurationValidForContent(subDurationSec, expectedDurationSeconds, isMovie);
        var dubValid = IsDurationValidForContent(dubDurationSec, expectedDurationSeconds, isMovie);

        if (!dubValid && subValid)
        {
            return new DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: false, subDurationSec, dubDurationSec);
        }

        if (!subValid && dubValid && dubDurationSec.HasValue)
        {
            return new DualAudioSyncDecision(UseDubVideo: true, IncludeAltAudio: false, subDurationSec, dubDurationSec);
        }

        if (subDurationSec is > 10 && dubDurationSec is > 10)
        {
            var delta = Math.Abs(dubDurationSec.Value - subDurationSec.Value);
            if (delta <= MaxDualAudioDurationDeltaSeconds)
            {
                return new DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: true, subDurationSec, dubDurationSec);
            }

            // Never hijack a working/primary sub stream for an unprobed/dead dub (e.g. Cloudflare 403/502).
        if (dubDurationSec is not > 10)
        {
            return new DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: false, subDurationSec, dubDurationSec);
        }

        return new DualAudioSyncDecision(UseDubVideo: preferEng, IncludeAltAudio: false, subDurationSec, dubDurationSec);
        }

        // Never hijack a working/primary sub stream for an unprobed/dead dub (e.g. Cloudflare 403/502).
        if (dubDurationSec is not > 10)
        {
            return new DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: false, subDurationSec, dubDurationSec);
        }

        return new DualAudioSyncDecision(UseDubVideo: preferEng, IncludeAltAudio: false, subDurationSec, dubDurationSec);
    }

    internal static async Task<DualAudioSyncDecision> ResolveDualAudioSyncAsync(
        Playback subTicket,
        Playback dubTicket,
        bool preferEng,
        string label,
        ILogger? logger,
        CancellationToken cancellationToken,
        double? knownSubDurationSec = null,
        int? expectedDurationSeconds = null,
        bool isMovie = false)
    {
        var subTask = knownSubDurationSec.HasValue
            ? Task.FromResult(knownSubDurationSec)
            : ProbeDurationSecondsAsync(subTicket.Url, subTicket.Secret, logger, cancellationToken);
        var dubTask = ProbeDurationSecondsAsync(dubTicket.Url, dubTicket.Secret, logger, cancellationToken);
        await Task.WhenAll(subTask, dubTask).ConfigureAwait(false);
        var subDur = await subTask.ConfigureAwait(false);
        var dubDur = await dubTask.ConfigureAwait(false);
        var decision = EvaluateDualAudioSync(subDur, dubDur, preferEng, expectedDurationSeconds, isMovie);
        if (!decision.IncludeAltAudio)
        {
            logger?.LogInformation(
                "DirectStream dual-audio sync guard for {Label}: sub={Sub}s dub={Dub}s preferEng={PreferEng} -> useDubVideo={UseDubVideo} (omitting mismatched alt track)",
                label,
                decision.SubDurationSec?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? "?",
                decision.DubDurationSec?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? "?",
                preferEng,
                decision.UseDubVideo);
        }

        return decision;
    }
}
