using System.Collections.Concurrent;
using System.Diagnostics;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Provides stabilized live Matroska piping and atomic LRU-cached seekable MKV remuxing
/// for <see cref="Controllers.DirectStreamController"/>.
/// </summary>
internal static partial class DirectMkvCacheHelper
{
    private const string CacheDir = "/tmp/animekai-direct-cache";
    private const int MaxCacheFiles = MkvDualAudioHelper.DefaultMaxCacheFiles;
    private static readonly long MaxCacheBytes = MkvDualAudioHelper.ResolveMaxCacheBytes();

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RemuxLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<string?>> InProgressRemuxes = new(StringComparer.OrdinalIgnoreCase);

    internal static string GetCachePath(string cacheKey)
    {
        var safeKey = SanitizeKey(cacheKey);
        return Path.Combine(CacheDir, $"{safeKey}.mkv");
    }

    internal static Task<string?>? GetInProgressTask(string cacheKey) =>
        InProgressRemuxes.TryGetValue(SanitizeKey(cacheKey), out var task) && !task.IsCompleted ? task : null;

    internal static Task<string?> StartOrJoinBackgroundRemux(
        string cacheKey,
        Func<List<string>> buildDiskArgs,
        ILogger logger,
        int? expectedDurationSeconds = null,
        bool isMovie = false)
    {
        var safeKey = SanitizeKey(cacheKey);
        return InProgressRemuxes.GetOrAdd(safeKey, _ => Task.Run(async () =>
        {
            try
            {
                return await EnsureCachedMkvCoreAsync(safeKey, buildDiskArgs, logger, CancellationToken.None, expectedDurationSeconds, isMovie).ConfigureAwait(false);
            }
            finally
            {
                InProgressRemuxes.TryRemove(safeKey, out Task<string?>? _);
            }
        }));
    }

    internal static async Task<string?> EnsureCachedMkvAsync(
        string cacheKey,
        Func<List<string>> buildDiskArgs,
        ILogger logger,
        CancellationToken cancellationToken,
        int? expectedDurationSeconds = null,
        bool isMovie = false)
    {
        var safeKey = SanitizeKey(cacheKey);
        if (InProgressRemuxes.TryGetValue(safeKey, out var existing))
        {
            return await existing.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await EnsureCachedMkvCoreAsync(safeKey, buildDiskArgs, logger, cancellationToken, expectedDurationSeconds, isMovie).ConfigureAwait(false);
    }

    internal static List<string> BuildFfmpegArgs(
        Playback ticket,
        ResolvedVideo resolved,
        Playback? dubTicket,
        bool preferEng,
        string? audioLang,
        string outputTarget,
        bool isPipe,
        bool useDubVideo = false,
        bool includeAltAudio = true)
    {
        var dubOnlyMode = dubTicket is not null && useDubVideo && !includeAltAudio;
        var primaryTicket = dubOnlyMode ? dubTicket! : ticket;
        var secondaryTicket = (!dubOnlyMode && includeAltAudio) ? dubTicket : null;

        var primaryIsHls = primaryTicket.Url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
        var args = new List<string>
        {
            "-nostdin", "-hide_banner", "-loglevel", "warning",
            "-fflags", "+genpts+discardcorrupt",
            "-err_detect", "ignore_err",
            "-avoid_negative_ts", "make_zero",
            "-start_at_zero",
            "-analyzeduration", isPipe ? "1500000" : "5000000",
            "-probesize", isPipe ? "1500000" : "5000000",
        };
        if (!isPipe)
        {
            args.Add("-y");
        }
        args.AddRange([
            "-user_agent", primaryTicket.Secret,
            "-reconnect", "1", "-reconnect_streamed", "1",
            "-reconnect_on_network_error", "1",
            "-reconnect_delay_max", "5", "-rw_timeout", "20000000"
        ]);
        if (primaryIsHls)
        {
            args.AddRange(["-m3u8_hold_counters", "2", "-max_reload", "2"]);
        }
        else
        {
            args.AddRange(["-reconnect_on_http_error", "429,500,502,503,504"]);
        }

        args.AddRange(["-i", primaryTicket.Url]);

        var subStartIndex = 1;
        if (secondaryTicket is not null)
        {
            var secondaryIsHls = secondaryTicket.Url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
            args.AddRange([
                "-user_agent", secondaryTicket.Secret,
                "-reconnect", "1", "-reconnect_streamed", "1",
                "-reconnect_on_network_error", "1",
                "-reconnect_delay_max", "2", "-rw_timeout", "15000000"
            ]);
            if (secondaryIsHls)
            {
                args.AddRange(["-m3u8_hold_counters", "2", "-max_reload", "2"]);
            }
            else
            {
                args.AddRange(["-reconnect_on_http_error", "429,500,502,503,504"]);
            }
            args.AddRange(["-i", secondaryTicket.Url]);
            subStartIndex = 2;
        }

        // Sparse VTT subtitle inputs stall live pipe probing/muxing; mux subtitles only into the cached file.
        // Skip sub-sourced subtitles when playing dub-only video due to duration/intro mismatch.
        var subs = dubOnlyMode ? [] : (resolved.Subtitles ?? []);
        var subUrls = (isPipe || dubOnlyMode) ? [] : ticket.Subtitles.Take(8).ToList();
        foreach (var subUrl in subUrls)
        {
            args.AddRange(["-rw_timeout", "15000000", "-i", subUrl]);
        }

        if (dubOnlyMode)
        {
            args.AddRange(["-map", "0:v:0?", "-map", "0:a:0?", "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "title=English"]);
        }
        else if (preferEng && secondaryTicket is not null)
        {
            args.AddRange(["-map", "0:v:0?", "-map", "1:a:0?", "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "title=English"]);
            args.AddRange(["-map", "0:a:0?", "-metadata:s:a:1", "language=jpn", "-metadata:s:a:1", "title=Japanese"]);
        }
        else
        {
            args.AddRange(["-map", "0:v:0?", "-map", "0:a:0?"]);
            if (!string.IsNullOrEmpty(audioLang))
            {
                args.AddRange(["-metadata:s:a:0", $"language={audioLang}", "-metadata:s:a:0", audioLang == "jpn" ? "title=Japanese" : $"title={audioLang}"]);
            }

            if (secondaryTicket is not null)
            {
                args.AddRange(["-map", "1:a:0?", "-metadata:s:a:1", "language=eng", "-metadata:s:a:1", "title=English"]);
            }
        }

        for (var i = 0; i < subUrls.Count; i++)
        {
            var meta = i < subs.Count ? subs[i] : null;
            args.AddRange([
                "-map", $"{i + subStartIndex}:s:0?",
                $"-metadata:s:s:{i}", $"title={meta?.Label ?? "Subtitles"}",
                $"-metadata:s:s:{i}", $"language={meta?.Language ?? "eng"}"
            ]);
        }

        if (isPipe)
        {
            args.AddRange(["-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-f", "matroska", outputTarget]);
        }
        else
        {
            args.AddRange(["-c:v", "copy", "-c:a", "copy", "-c:s", "srt", "-f", "matroska", outputTarget]);
        }

        return args;
    }

    internal static string TruncateStderr(string err, int maxChars = 1500)
    {
        if (string.IsNullOrEmpty(err) || err.Length <= maxChars)
        {
            return err;
        }

        var headLen = maxChars / 2;
        var tailLen = maxChars - headLen;
        return $"{err[..headLen]}\n... [truncated {err.Length - maxChars} chars] ...\n{err[^tailLen..]}";
    }

    internal static async Task<bool> StreamLiveAsync(
        Func<bool, List<string>> buildPipeArgs,
        bool hasDubTicket,
        Stream outputStream,
        string label,
        ILogger logger,
        CancellationToken cancellationToken,
        Action? onLiveStarted = null,
        Action? onBeforeWrite = null)
    {
        var ffmpegPath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg") ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : "ffmpeg";
        var includeDub = hasDubTicket;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var args = buildPipeArgs(includeDub);
            using var proc = StartFfmpeg(ffmpegPath, args);
            if (proc is null)
            {
                return false;
            }

            var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                var headBuf = new byte[8192];
                var headRead = 0;
                var headTimedOut = false;
                using var headCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headCts.CancelAfter(TimeSpan.FromSeconds(25));
                try
                {
                    while (headRead < headBuf.Length)
                    {
                        var n = await proc.StandardOutput.BaseStream.ReadAsync(headBuf.AsMemory(headRead, headBuf.Length - headRead), headCts.Token).ConfigureAwait(false);
                        if (n == 0)
                        {
                            break;
                        }

                        headRead += n;
                        if (headRead >= 1024)
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    headTimedOut = true;
                }

                if (headTimedOut || headRead == 0)
                {
                    KillProcess(proc);
                    var err = (await stderrTask.ConfigureAwait(false)).Trim();
                    logger.LogWarning(
                        "DirectStream live MKV produced no data ({Reason}, attempt {Attempt}, dub={Dub}) for {Label}: {Err}",
                        headTimedOut ? "timeout" : "exit",
                        attempt + 1,
                        includeDub,
                        label,
                        TruncateStderr(err));
                    if (attempt == 0)
                    {
                        includeDub = false;
                        continue;
                    }

                    return false;
                }

                onBeforeWrite?.Invoke();
                onLiveStarted?.Invoke();
                await outputStream.WriteAsync(headBuf.AsMemory(0, headRead), cancellationToken).ConfigureAwait(false);
                await proc.StandardOutput.BaseStream.CopyToAsync(outputStream, 65536, cancellationToken).ConfigureAwait(false);
                await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (proc.ExitCode != 0 && !cancellationToken.IsCancellationRequested)
                {
                    var err = (await stderrTask.ConfigureAwait(false)).Trim();
                    if (!string.IsNullOrWhiteSpace(err))
                    {
                        logger.LogWarning("DirectStream ffmpeg exited {Code} for {Label}: {Stderr}", proc.ExitCode, label, TruncateStderr(err));
                    }
                }

                return true;
            }
            catch (OperationCanceledException)
            {
                KillProcess(proc);
                throw;
            }
            catch (IOException)
            {
                KillProcess(proc);
                return true;
            }
        }

        return false;
    }

    private static async Task<string?> EnsureCachedMkvCoreAsync(
        string safeKey,
        Func<List<string>> buildDiskArgs,
        ILogger logger,
        CancellationToken cancellationToken,
        int? expectedDurationSeconds = null,
        bool isMovie = false)
    {
        var minDurationSeconds = ResolveMinimumValidDurationSeconds(expectedDurationSeconds, isMovie);
        Directory.CreateDirectory(CacheDir);
        var cachePath = Path.Combine(CacheDir, $"{safeKey}.mkv");
        if (File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, expectedDurationSeconds, logger, cancellationToken, minDurationSeconds).ConfigureAwait(false))
            {
                MkvDualAudioHelper.Touch(cachePath);
                return cachePath;
            }

            try { File.Delete(cachePath); } catch (IOException) { /* busy */ }
        }

        var globalGate = MkvDualAudioHelper.GlobalActiveRemuxGate;
        await globalGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var gate = RemuxLocks.GetOrAdd(safeKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var partPath = Path.Combine(CacheDir, $"{safeKey}.mkv.part");
        MkvDualAudioHelper.RegisterActivePart(partPath);
        try
        {
            if (File.Exists(cachePath))
            {
                if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, expectedDurationSeconds, logger, cancellationToken, minDurationSeconds).ConfigureAwait(false))
                {
                    MkvDualAudioHelper.Touch(cachePath);
                    return cachePath;
                }

                try { File.Delete(cachePath); } catch (IOException) { /* busy */ }
            }

            MkvDualAudioHelper.PruneCache(CacheDir, MaxCacheFiles, MaxCacheBytes);
            var ffmpegPath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg") ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : "ffmpeg";
            var args = buildDiskArgs();
            using var proc = StartFfmpeg(ffmpegPath, args);
            if (proc is null)
            {
                return null;
            }

            StreamCacheEventHub.NotifyStarted(safeKey, "direct", safeKey);
            string stderr;
            int exitCode;
            using var remuxCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            remuxCts.CancelAfter(TimeSpan.FromMinutes(45));
            try
            {
                var stderrTask = proc.StandardError.ReadToEndAsync(remuxCts.Token);
                await proc.WaitForExitAsync(remuxCts.Token).ConfigureAwait(false);
                stderr = (await stderrTask.ConfigureAwait(false)).Trim();
                exitCode = proc.ExitCode;
            }
            catch
            {
                KillProcess(proc);
                throw;
            }

            var validMkv = exitCode == 0 &&
                File.Exists(partPath) &&
                await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(partPath, expectedDurationSeconds, logger, cancellationToken, minDurationSeconds).ConfigureAwait(false);

            if (!validMkv && MkvRemuxHelper.ShouldRetryWithoutSubtitles(exitCode, stderr, hasSubtitles: args.Any(a => a.Contains(".vtt", StringComparison.OrdinalIgnoreCase))))
            {
                logger.LogWarning("DirectStream MKV cache remux retrying without external subtitles for {Key} after subtitle error", safeKey);
                if (File.Exists(partPath))
                {
                    try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                }

                var stripped = new List<string>(args.Count);
                for (var i = 0; i < args.Count; i++)
                {
                    if (args[i] == "-rw_timeout" && i + 3 < args.Count && args[i + 2] == "-i" && args[i + 3].Contains(".vtt", StringComparison.OrdinalIgnoreCase))
                    {
                        i += 3;
                        continue;
                    }
                    if (args[i] == "-map" && i + 1 < args.Count && args[i + 1].Contains(":s:", StringComparison.OrdinalIgnoreCase))
                    {
                        i += 1;
                        continue;
                    }
                    if (args[i].StartsWith("-metadata:s:s:", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                    {
                        i += 1;
                        continue;
                    }
                    stripped.Add(args[i]);
                }

                using var retryProc = StartFfmpeg(ffmpegPath, stripped);
                if (retryProc is not null)
                {
                    using var retryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    retryCts.CancelAfter(TimeSpan.FromMinutes(45));
                    try
                    {
                        var retryErrTask = retryProc.StandardError.ReadToEndAsync(retryCts.Token);
                        await retryProc.WaitForExitAsync(retryCts.Token).ConfigureAwait(false);
                        stderr = (await retryErrTask.ConfigureAwait(false)).Trim();
                    }
                    catch
                    {
                        KillProcess(retryProc);
                        throw;
                    }

                    exitCode = retryProc.ExitCode;
                    validMkv = retryProc.ExitCode == 0 &&
                        File.Exists(partPath) &&
                        await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(partPath, expectedDurationSeconds, logger, cancellationToken, minDurationSeconds).ConfigureAwait(false);
                }
            }

            if (!validMkv)
            {
                logger.LogWarning("DirectStream MKV cache remux failed ({Code}) for {Key}: {Err}", exitCode, safeKey, TruncateStderr(stderr));
                if (File.Exists(partPath))
                {
                    try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                }

                StreamCacheEventHub.NotifyFailed(safeKey, "direct", safeKey);
                return null;
            }

            File.Move(partPath, cachePath, overwrite: true);
            MkvDualAudioHelper.Touch(cachePath);
            var finalLen = new FileInfo(cachePath).Length;
            StreamCacheEventHub.NotifyReady(safeKey, "direct", safeKey, cachePath, finalLen);
            var sizeMb = finalLen / (1024.0 * 1024.0);
            logger.LogInformation("Cached DirectStream MKV {Key} (size={SizeMb:F1}MB)", safeKey, sizeMb);
            return cachePath;
        }
        catch
        {
            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch (IOException) { /* busy */ }
            }

            throw;
        }
        finally
        {
            MkvDualAudioHelper.UnregisterActivePart(partPath);
            gate.Release();
            globalGate.Release();
        }
    }
}
