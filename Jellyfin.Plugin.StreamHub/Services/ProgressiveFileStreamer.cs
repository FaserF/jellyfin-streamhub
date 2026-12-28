using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Streams a growing <c>.part</c> Matroska file written by a single background <c>ffmpeg</c> process,
/// supporting <c>Range: bytes=X-</c> resume inside downloaded data and clean EOF when remux finishes.
/// </summary>
internal static class ProgressiveFileStreamer
{
    private const int InitialReadyBytes = 16 * 1024;
    private const int CopyBufferSize = 65536;
    private const int PollDelayMs = 75;

    internal static bool TryParseRangeStart(string? rangeHeader, out long startOffset, out long? endOffset)
    {
        startOffset = 0;
        endOffset = null;
        if (string.IsNullOrWhiteSpace(rangeHeader) ||
            !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = rangeHeader["bytes=".Length..].Trim();
        var comma = spec.IndexOf(',');
        if (comma >= 0)
        {
            spec = spec[..comma].Trim();
        }

        var dash = spec.IndexOf('-');
        if (dash <= 0)
        {
            return false;
        }

        if (!long.TryParse(spec[..dash], out var start) || start < 0)
        {
            return false;
        }

        startOffset = start;
        var endPart = spec[(dash + 1)..].Trim();
        if (endPart.Length > 0 && long.TryParse(endPart, out var end) && end >= start)
        {
            endOffset = end;
        }

        return true;
    }

    internal static async Task<bool> StreamGrowingFileAsync(
        string partPath,
        string finalCachePath,
        Task<string?> remuxTask,
        HttpResponse response,
        long startOffset,
        long? endOffset,
        string label,
        ILogger logger,
        CancellationToken cancellationToken,
        Action? onStreamStarted = null,
        TimeSpan? initialWait = null,
        TimeSpan? seekWait = null)
    {
        var maxInitialWait = initialWait ?? TimeSpan.FromSeconds(15);
        var maxSeekWait = seekWait ?? TimeSpan.FromSeconds(30);
        var requiredBytes = startOffset > 0 ? startOffset + 1 : InitialReadyBytes;
        var deadline = DateTime.UtcNow + (startOffset > 0 ? maxSeekWait : maxInitialWait);

        string? activePath = null;
        while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            activePath = ResolveReadablePath(partPath, finalCachePath);
            if (activePath is not null)
            {
                try
                {
                    var len = new FileInfo(activePath).Length;
                    if (len >= requiredBytes || (remuxTask.IsCompleted && len > startOffset))
                    {
                        break;
                    }
                }
                catch (IOException)
                {
                    // File moved or momentarily locked; re-check on next tick.
                }
            }

            if (remuxTask.IsCompleted)
            {
                break;
            }

            await Task.Delay(PollDelayMs, cancellationToken).ConfigureAwait(false);
        }

        activePath = ResolveReadablePath(partPath, finalCachePath);
        if (activePath is null)
        {
            return false;
        }

        long initialLen;
        try
        {
            initialLen = new FileInfo(activePath).Length;
        }
        catch (IOException)
        {
            return false;
        }

        if (initialLen <= startOffset)
        {
            logger.LogWarning(
                "Progressive stream for {Label} had insufficient data (len={Len}, offset={Offset}, remuxDone={Done})",
                label, initialLen, startOffset, remuxTask.IsCompleted);
            return false;
        }

        var isFinalComplete = remuxTask.IsCompleted && string.Equals(activePath, finalCachePath, StringComparison.OrdinalIgnoreCase);
        long? effectiveEndOffset = endOffset;
        // Never freeze Content-Length or Content-Range to initialLen while the .part file is still growing:
        // open-ended ranges must stream continuously until the background remux reaches final EOF.
        var isPartial = startOffset > 0 && (isFinalComplete || effectiveEndOffset.HasValue);
        response.StatusCode = isPartial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
        response.ContentType = "video/x-matroska";
        // Only advertise byte-range support once the file is finalized; otherwise players (mpv/ExoPlayer)
        // issue out-of-bounds seeks for Matroska Cues/SeekHead at the tail and fail with 503 on first play.
        response.Headers["Accept-Ranges"] = isFinalComplete ? "bytes" : "none";
        response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        response.Headers["X-Accel-Buffering"] = "no";
        if (isPartial)
        {
            var rangeEnd = effectiveEndOffset.HasValue
                ? Math.Min(effectiveEndOffset.Value, Math.Max(startOffset, initialLen - 1))
                : Math.Max(startOffset, initialLen - 1);
            effectiveEndOffset = rangeEnd;
            var totalToken = isFinalComplete
                ? initialLen.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "*";
            response.Headers["Content-Range"] = $"bytes {startOffset}-{rangeEnd}/{totalToken}";
            response.ContentLength = rangeEnd - startOffset + 1;
        }
        else if (isFinalComplete && !effectiveEndOffset.HasValue)
        {
            response.ContentLength = initialLen;
        }

        onStreamStarted?.Invoke();

        var position = isPartial ? startOffset : 0L;
        var buffer = new byte[CopyBufferSize];
        var idleSinceUtc = DateTime.UtcNow;
        var maxIdleWhileRemuxing = TimeSpan.FromSeconds(180);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var currentPath = ResolveReadablePath(partPath, finalCachePath);
                if (currentPath is null)
                {
                    break;
                }

                bool readAny = false;
                try
                {
                    await using var fs = new FileStream(
                        currentPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete,
                        CopyBufferSize,
                        useAsync: true);

                    if (position < fs.Length)
                    {
                        fs.Seek(position, SeekOrigin.Begin);
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            var remaining = effectiveEndOffset.HasValue ? (effectiveEndOffset.Value - position + 1) : CopyBufferSize;
                            if (remaining <= 0)
                            {
                                await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                                return true;
                            }

                            var toRead = (int)Math.Min(buffer.Length, remaining);
                            var n = await fs.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                            if (n == 0)
                            {
                                break;
                            }

                            await response.Body.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                            position += n;
                            readAny = true;
                            idleSinceUtc = DateTime.UtcNow;
                        }

                        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (FileNotFoundException)
                {
                    // Atomic rename from .part -> .mkv happened mid-loop; retry against finalCachePath.
                    continue;
                }
                catch (IOException) when (remuxTask.IsCompleted && position > startOffset)
                {
                    break;
                }

                if (remuxTask.IsCompleted && !readAny)
                {
                    var finalPath = ResolveReadablePath(partPath, finalCachePath);
                    if (finalPath is null)
                    {
                        break;
                    }

                    long finalLen = 0;
                    try { finalLen = new FileInfo(finalPath).Length; } catch (IOException) { /* ignore */ }
                    if (position >= finalLen)
                    {
                        break;
                    }

                    continue;
                }

                if (!readAny)
                {
                    if (DateTime.UtcNow - idleSinceUtc > maxIdleWhileRemuxing)
                    {
                        logger.LogWarning("Progressive stream idle timeout ({Sec}s) for {Label} at byte {Pos}", maxIdleWhileRemuxing.TotalSeconds, label, position);
                        break;
                    }

                    await Task.Delay(PollDelayMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("Client disconnected from progressive stream {Label} at byte {Pos}", label, position);
        }
        catch (IOException) when (response.HasStarted)
        {
            logger.LogDebug("Socket closed during progressive stream {Label} at byte {Pos}", label, position);
        }

        return true;
    }

    private static string? ResolveReadablePath(string partPath, string finalCachePath)
    {
        if (File.Exists(finalCachePath))
        {
            return finalCachePath;
        }

        return File.Exists(partPath) ? partPath : null;
    }
}
