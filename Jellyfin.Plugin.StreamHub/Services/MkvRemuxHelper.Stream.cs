using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class MkvRemuxHelper
{
    internal static async Task<bool> StreamConsumetLiveMkvAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        Stream outputStream,
        ILogger logger,
        CancellationToken cancellationToken,
        string? ytDubAudioUrl = null,
        Action? onLiveStarted = null,
        ConsumetDynamicDirectResolver? dynamicResolver = null)
    {
        var preferredCat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var sourceCat = preferredCat;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var resolved = await ResolveFfmpegInputsAsync(consumetBaseUrl, provider, episodeId, sourceCat, cancellationToken, dynamicResolver, logger).ConfigureAwait(false);
            if (resolved == null)
            {
                return false;
            }

            var (streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, altBestVideoIdx, audioTracks, effectiveCat, headers, proxyUrl) = resolved.Value;
            var isYtDub = !string.IsNullOrWhiteSpace(ytDubAudioUrl);
            var finalAltAudio = isYtDub ? ytDubAudioUrl : altAudioUrl;
            var targetAudioPref = audioTracks.Count > 1 ? preferredCat : effectiveCat;
            // Sparse subtitle streams make ffprobe (Jellyfin's analyzeduration 200M) wait for the full window on a live pipe,
            // causing endless loading; subtitles are muxed only into the cached file.
            var psi = BuildFfmpegProcessStartInfo(streamUrl, finalAltAudio, targetAudioPref, new List<ConsumetSubtitle>(), bestVideoIdx, audioTracks, "pipe:1", isPipe: true, isYtDub: isYtDub, headers: headers, proxyUrl: proxyUrl, altBestVideoIdx: altBestVideoIdx);
            using var proc = Process.Start(psi);
            if (proc == null)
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
                headCts.CancelAfter(TimeSpan.FromSeconds(12));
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
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
                    var errTail = string.Empty;
                    try
                    {
                        var errText = await stderrTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(errText))
                        {
                            errTail = errText.Trim().Replace('\n', ' ').Replace('\r', ' ');
                            if (errTail.Length > 360) errTail = errTail[^360..];
                        }
                    }
                    catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
                    {
                        // stderr drain is best-effort only
                    }

                    logger.LogWarning("Consumet live MKV produced no data ({Reason}) for {Provider}/{Ep} source={Src}; {Next}{Err}", headTimedOut ? "timeout" : "exit", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(sourceCat), sourceCat == "dub" ? "falling back to sub" : "retrying", string.IsNullOrEmpty(errTail) ? string.Empty : $" | stderr={LogSanitizer.Sanitize(errTail)}");
                    InputCache.TryRemove($"{provider}_{episodeId}_{sourceCat}", out _);
                    dynamicResolver?.Invalidate(provider, episodeId, sourceCat);
                    if (sourceCat == "dub")
                    {
                        sourceCat = "sub";
                        continue;
                    }

                    if (attempt == 0)
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return false;
                }

                MarkLiveStreamed(provider, episodeId, preferredCat);
                onLiveStarted?.Invoke();
                await outputStream.WriteAsync(headBuf.AsMemory(0, headRead), cancellationToken).ConfigureAwait(false);
                await proc.StandardOutput.BaseStream.CopyToAsync(outputStream, 65536, cancellationToken).ConfigureAwait(false);
                await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (proc.ExitCode != 0)
                {
                    var err = await stderrTask.ConfigureAwait(false);
                    logger.LogWarning("Consumet live MKV stream exited with {Code} for {Provider}/{Ep}: {Err}", proc.ExitCode, LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(err));
                }

                return true;
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* already exited */ }
                throw;
            }
            catch (IOException)
            {
                return true;
            }
            finally
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
            }
        }

        return false;
    }

    internal static Task<string?> EnsureConsumetMkvAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        ILogger logger,
        CancellationToken cancellationToken) =>
        EnsureConsumetMkvAsync(consumetBaseUrl, provider, episodeId, "sub", logger, cancellationToken);

    private static readonly ConcurrentDictionary<string, DateTime> ConsumetNegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<string?>> InProgressConsumetRemuxes = new(StringComparer.OrdinalIgnoreCase);

    internal static Task<string?>? GetInProgressTask(string provider, string episodeId, string category = "sub", string? ytDubId = null)
    {
        var key = BuildConsumetCacheKey(provider, episodeId, category, ytDubId);
        return InProgressConsumetRemuxes.TryGetValue(key, out var task) && !task.IsCompleted ? task : null;
    }

    internal static string BuildConsumetCacheKey(string provider, string episodeId, string category = "sub", string? ytDubId = null)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var suffix = cat == "dub" ? "_dub" : string.Empty;
        var ytSuffix = !string.IsNullOrWhiteSpace(ytDubId) ? $"_yt_{ytDubId}" : string.Empty;
        return $"{provider}_{episodeId}{suffix}{ytSuffix}".Replace('/', '_').Replace('\\', '_').Replace(' ', '_');
    }

    internal static Task<string?> StartOrJoinBackgroundRemux(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        ILogger logger,
        string? ytDubId = null,
        string? ytDubAudioUrl = null,
        ConsumetDynamicDirectResolver? dynamicResolver = null,
        bool isPrefetch = false)
    {
        var key = BuildConsumetCacheKey(provider, episodeId, category, ytDubId);
        return InProgressConsumetRemuxes.GetOrAdd(key, _ => Task.Run(async () =>
        {
            try
            {
                return await EnsureConsumetMkvAsync(
                    consumetBaseUrl,
                    provider,
                    episodeId,
                    category,
                    logger,
                    CancellationToken.None,
                    ytDubId,
                    ytDubAudioUrl,
                    dynamicResolver,
                    isPrefetch).ConfigureAwait(false);
            }
            finally
            {
                InProgressConsumetRemuxes.TryRemove(key, out Task<string?>? _);
            }
        }));
    }

    internal static bool IsInConsumetNegativeCache(string provider, string episodeId, string category)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        return ConsumetNegativeCache.TryGetValue($"{provider}:{episodeId}:{cat}", out var until) && DateTime.UtcNow < until;
    }

    internal static void MarkConsumetFailure(string provider, string episodeId, string category)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        ConsumetNegativeCache[$"{provider}:{episodeId}:{cat}"] = DateTime.UtcNow.AddMinutes(5);
    }

    internal static bool ShouldRetryWithoutSubtitles(int exitCode, string? stderr, bool hasSubtitles)
    {
        if (exitCode == 0 || !hasSubtitles || string.IsNullOrWhiteSpace(stderr))
        {
            return false;
        }

        // Retry without external subtitles on any subtitle HTTP, timeout, or format error so MKV caching never stalls.
        return stderr.Contains("403 Forbidden", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("404 Not Found", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("429 Too Many", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Server returned 4", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Server returned 5", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Connection timed out", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Operation timed out", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains(".vtt", StringComparison.OrdinalIgnoreCase) && stderr.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("subtitles", StringComparison.OrdinalIgnoreCase) && stderr.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase);
    }

    internal static void ClearConsumetNegativeCache() => ConsumetNegativeCache.Clear();

    internal static async Task<string?> EnsureConsumetMkvAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        ILogger logger,
        CancellationToken cancellationToken,
        string? ytDubId = null,
        string? ytDubAudioUrl = null,
        ConsumetDynamicDirectResolver? dynamicResolver = null,
        bool isPrefetch = false)
    {
        const string cacheDir = "/tmp/animekai-consumet-cache";
        const int maxFiles = MkvDualAudioHelper.DefaultMaxCacheFiles;
        var maxBytes = MkvDualAudioHelper.ResolveMaxCacheBytes();
        Directory.CreateDirectory(cacheDir);

        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var suffix = cat == "dub" ? "_dub" : string.Empty;
        var ytSuffix = !string.IsNullOrWhiteSpace(ytDubId) ? $"_yt_{ytDubId}" : string.Empty;
        var safeKey = $"{provider}_{episodeId}{suffix}{ytSuffix}".Replace('/', '_').Replace('\\', '_').Replace(' ', '_');
        var cachePath = Path.Combine(cacheDir, $"{safeKey}.mkv");
        if (File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, null, logger, cancellationToken).ConfigureAwait(false))
            {
                MkvDualAudioHelper.Touch(cachePath);
                return cachePath;
            }

            try { File.Delete(cachePath); } catch (IOException) { /* busy */ }
        }

        if (IsInConsumetNegativeCache(provider, episodeId, cat) && dynamicResolver is null)
        {
            logger.LogDebug("ConsumetNegativeCache hit for {Provider}/{Ep} ({Cat}); failing fast.", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(cat));
            return null;
        }

        var foregroundEntered = false;
        var globalGate = MkvDualAudioHelper.GlobalActiveRemuxGate;
        if (isPrefetch)
        {
            if (MkvDualAudioHelper.ActiveForegroundRemuxCount > 0)
            {
                logger.LogDebug("Skipping prefetch for {Provider}/{Ep} ({Cat}): foreground remux active.", provider, episodeId, cat);
                return null;
            }

            if (!await globalGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                logger.LogDebug("Skipping prefetch for {Provider}/{Ep} ({Cat}): active remux already running.", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(cat));
                return null;
            }
        }
        else
        {
            await globalGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            MkvDualAudioHelper.EnterForegroundRemux();
            foregroundEntered = true;
        }

        var sw = Stopwatch.StartNew();

        var gate = RemuxLocks.GetOrAdd($"c_{safeKey}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var partPath = $"{cachePath}.part";
        MkvDualAudioHelper.RegisterActivePart(partPath);
        try
        {
            if (File.Exists(cachePath))
            {
                if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, null, logger, cancellationToken).ConfigureAwait(false))
                {
                    MkvDualAudioHelper.Touch(cachePath);
                    return cachePath;
                }

                try { File.Delete(cachePath); } catch (IOException) { /* busy */ }
            }

            MkvDualAudioHelper.PruneCache(cacheDir, maxFiles, maxBytes);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var resolveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                resolveCts.CancelAfter(TimeSpan.FromSeconds(15));
                (string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, int AltBestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)? resolved;
                try
                {
                    resolved = await ResolveFfmpegInputsAsync(consumetBaseUrl, provider, episodeId, cat, resolveCts.Token, dynamicResolver, logger).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("ResolveFfmpegInputs timed out after 15s for {Provider}/{Ep} ({Cat}, attempt {Attempt}).", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(cat), attempt + 1);
                    if (attempt == 0) continue;
                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                if (resolved == null)
                {
                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                var (streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, altBestVideoIdx, audioTracks, effectiveCat, headers, proxyUrl) = resolved.Value;
                var isYtDub = !string.IsNullOrWhiteSpace(ytDubAudioUrl);
                var finalAltAudio = isYtDub ? ytDubAudioUrl : altAudioUrl;
                var targetAudioPref = audioTracks.Count > 1 ? cat : effectiveCat;
                var activeSubs = FilterBlockedSubtitles(subs);
                var psi = BuildFfmpegProcessStartInfo(streamUrl, finalAltAudio, targetAudioPref, activeSubs, bestVideoIdx, audioTracks, partPath, isYtDub: isYtDub, headers: headers, proxyUrl: proxyUrl, altBestVideoIdx: altBestVideoIdx);

                using var proc = Process.Start(psi);
                if (proc == null)
                {
                    MarkConsumetFailure(provider, episodeId, cat);
                    return null;
                }

                StreamCacheEventHub.NotifyStarted(safeKey, provider, episodeId);
                string stderr;
                int exitCode;
                using var remuxCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                remuxCts.CancelAfter(TimeSpan.FromMinutes(45));
                try
                {
                    var stderrTask = proc.StandardError.ReadToEndAsync(remuxCts.Token);
                    await proc.WaitForExitAsync(remuxCts.Token).ConfigureAwait(false);
                    stderr = await stderrTask.ConfigureAwait(false);
                    exitCode = proc.ExitCode;
                }
                catch
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
                    if (File.Exists(partPath))
                    {
                        try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                    }

                    throw;
                }

                // External subtitle CDNs frequently return 403/404; retry immediately without subs so MKV caching & prefetch never stall.
                if (ShouldRetryWithoutSubtitles(exitCode, stderr, activeSubs.Count > 0))
                {
                    MarkBlockedSubtitleHosts(activeSubs, stderr);
                    logger.LogInformation("Retrying Consumet MKV remux without external subtitles for {Provider}/{Ep} ({Cat}) after subtitle input error (host paused 15m): {Err}", provider, episodeId, cat, stderr.Trim().Replace('\n', ' ').Replace('\r', ' '));
                    if (File.Exists(partPath))
                    {
                        try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                    }

                    activeSubs = [];
                    var retryPsi = BuildFfmpegProcessStartInfo(streamUrl, finalAltAudio, targetAudioPref, activeSubs, bestVideoIdx, audioTracks, partPath, isYtDub: isYtDub, headers: headers, proxyUrl: proxyUrl, altBestVideoIdx: altBestVideoIdx);
                    using var retryProc = Process.Start(retryPsi);
                    if (retryProc != null)
                    {
                        using var retryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        retryCts.CancelAfter(TimeSpan.FromMinutes(45));
                        try
                        {
                            var retryErrTask = retryProc.StandardError.ReadToEndAsync(retryCts.Token);
                            await retryProc.WaitForExitAsync(retryCts.Token).ConfigureAwait(false);
                            stderr = await retryErrTask.ConfigureAwait(false);
                        }
                        catch
                        {
                            try { if (!retryProc.HasExited) retryProc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
                            if (File.Exists(partPath))
                            {
                                try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                            }

                            throw;
                        }

                        var retryValid = retryProc.ExitCode == 0 && File.Exists(partPath) &&
                            await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(partPath, durationSeconds, logger, cancellationToken).ConfigureAwait(false);
                        if (retryValid)
                        {
                            ConsumetNegativeCache.TryRemove($"{provider}:{episodeId}:{cat}", out _);
                            File.Move(partPath, cachePath, overwrite: true);
                            MkvDualAudioHelper.InvalidateValidation(partPath);
                            MkvDualAudioHelper.MarkValidated(cachePath);
                            MkvDualAudioHelper.Touch(cachePath);
                            var retryLen = new FileInfo(cachePath).Length;
                            StreamCacheEventHub.NotifyReady(safeKey, provider, episodeId, cachePath, retryLen);
                            var retrySizeMb = retryLen / (1024.0 * 1024.0);
                            logger.LogInformation("Cached Consumet MKV {Provider}/{Ep} (req={Cat}, eff={EffectiveCat}, subs=omitted, prefetch={Prefetch}, size={SizeMb:F1}MB, elapsed={ElapsedMs}ms)", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(cat), LogSanitizer.Sanitize(targetAudioPref), isPrefetch, retrySizeMb, sw.ElapsedMilliseconds);
                            return cachePath;
                        }
                    }
                }

                var validMkv = proc.ExitCode == 0 && File.Exists(partPath) &&
                    await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(partPath, durationSeconds, logger, cancellationToken).ConfigureAwait(false);

                if (!validMkv)
                {
                    logger.LogWarning("Consumet MKV remux incomplete/failed ({ExitCode}, attempt {Attempt}) for {Provider}/{Ep}: {Err}", proc.ExitCode, attempt + 1, LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(stderr));
                    if (File.Exists(partPath))
                    {
                        try { File.Delete(partPath); } catch (IOException) { /* busy */ }
                    }

                    InputCache.TryRemove($"{provider}_{episodeId}_{cat}", out _);
                    if (attempt == 0)
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    MarkConsumetFailure(provider, episodeId, cat);
                    StreamCacheEventHub.NotifyFailed(safeKey, provider, episodeId);
                    return null;
                }

                ConsumetNegativeCache.TryRemove($"{provider}:{episodeId}:{cat}", out _);
                File.Move(partPath, cachePath, overwrite: true);
                MkvDualAudioHelper.InvalidateValidation(partPath);
                MkvDualAudioHelper.MarkValidated(cachePath);
                MkvDualAudioHelper.Touch(cachePath);
                var finalLen = new FileInfo(cachePath).Length;
                StreamCacheEventHub.NotifyReady(safeKey, provider, episodeId, cachePath, finalLen);
                var sizeMb = finalLen / (1024.0 * 1024.0);
                logger.LogInformation("Cached Consumet MKV {Provider}/{Ep} (req={Cat}, eff={EffectiveCat}, prefetch={Prefetch}, size={SizeMb:F1}MB, elapsed={ElapsedMs}ms)", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(cat), LogSanitizer.Sanitize(targetAudioPref), isPrefetch, sizeMb, sw.ElapsedMilliseconds);
                return cachePath;
            }

            MarkConsumetFailure(provider, episodeId, cat);
            return null;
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
            if (foregroundEntered)
            {
                MkvDualAudioHelper.ExitForegroundRemux();
            }

            MkvDualAudioHelper.UnregisterActivePart(partPath);
            gate.Release();
            globalGate.Release();
        }
    }

}
