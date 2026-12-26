using System.Diagnostics;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectMkvCacheHelper
{
    internal readonly record struct DualAudioSyncDecision(bool UseDubVideo, bool IncludeAltAudio, double? SubDurationSec, double? DubDurationSec);

    private const double MaxDualAudioDurationDeltaSeconds = 0.50;

    internal static async Task<double?> ProbeDurationSecondsAsync(
        string url,
        string userAgent,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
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
        psi.ArgumentList.Add("-rw_timeout");
        psi.ArgumentList.Add("6000000");
        psi.ArgumentList.Add("-show_entries");
        psi.ArgumentList.Add("format=duration");
        psi.ArgumentList.Add("-of");
        psi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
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
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            var outputTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var raw = (await outputTask.ConfigureAwait(false)).Trim();
            _ = await stderrTask.ConfigureAwait(false);
            if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dur) &&
                dur > 10.0 && double.IsFinite(dur))
            {
                return dur;
            }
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

    internal static DualAudioSyncDecision EvaluateDualAudioSync(double? subDurationSec, double? dubDurationSec, bool preferEng)
    {
        if (subDurationSec is > 10 && dubDurationSec is > 10)
        {
            var delta = Math.Abs(dubDurationSec.Value - subDurationSec.Value);
            if (delta <= MaxDualAudioDurationDeltaSeconds)
            {
                return new DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: true, subDurationSec, dubDurationSec);
            }

            return new DualAudioSyncDecision(UseDubVideo: preferEng, IncludeAltAudio: false, subDurationSec, dubDurationSec);
        }

        return new DualAudioSyncDecision(UseDubVideo: preferEng, IncludeAltAudio: false, subDurationSec, dubDurationSec);
    }

    internal static async Task<DualAudioSyncDecision> ResolveDualAudioSyncAsync(
        Playback subTicket,
        Playback dubTicket,
        bool preferEng,
        string label,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        var subTask = ProbeDurationSecondsAsync(subTicket.Url, subTicket.Secret, logger, cancellationToken);
        var dubTask = ProbeDurationSecondsAsync(dubTicket.Url, dubTicket.Secret, logger, cancellationToken);
        await Task.WhenAll(subTask, dubTask).ConfigureAwait(false);
        var decision = EvaluateDualAudioSync(await subTask.ConfigureAwait(false), await dubTask.ConfigureAwait(false), preferEng);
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
