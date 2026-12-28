using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class ProgressiveFileStreamerTests
{
    [Theory]
    [InlineData("bytes=0-", true, 0, null)]
    [InlineData("bytes=1024-", true, 1024, null)]
    [InlineData("bytes=500-999", true, 500L, 999L)]
    [InlineData("bytes=-500", false, 0, null)]
    [InlineData("", false, 0, null)]
    [InlineData(null, false, 0, null)]
    public void TryParseRangeStart_ParsesValidRanges(string? header, bool expectedOk, long expectedStart, long? expectedEnd)
    {
        var ok = ProgressiveFileStreamer.TryParseRangeStart(header, out var start, out var end);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedStart, start);
            Assert.Equal(expectedEnd, end);
        }
    }

    [Fact]
    public async Task StreamGrowingFileAsync_TailsWritesUntilAtomicMove()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prog_tail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var partPath = Path.Combine(dir, "ep.mkv.part");
        var finalPath = Path.Combine(dir, "ep.mkv");
        try
        {
            var chunk1 = new byte[20000];
            var chunk2 = Encoding.UTF8.GetBytes("SECOND_CHUNK_PAYLOAD");
            Array.Fill<byte>(chunk1, (byte)'A');

            var tcs = new TaskCompletionSource<string?>();
            var writer = Task.Run(async () =>
            {
                await File.WriteAllBytesAsync(partPath, chunk1, TestContext.Current.CancellationToken);
                await Task.Delay(150, TestContext.Current.CancellationToken);
                await using (var fs = new FileStream(partPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    await fs.WriteAsync(chunk2, TestContext.Current.CancellationToken);
                    await fs.FlushAsync(TestContext.Current.CancellationToken);
                }

                await Task.Delay(100, TestContext.Current.CancellationToken);
                File.Move(partPath, finalPath, overwrite: true);
                tcs.SetResult(finalPath);
            }, TestContext.Current.CancellationToken);

            var http = new DefaultHttpContext();
            using var body = new MemoryStream();
            http.Response.Body = body;
            var started = false;

            var ok = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                finalPath,
                tcs.Task,
                http.Response,
                0,
                null,
                "test-ep",
                NullLogger.Instance,
                CancellationToken.None,
                onStreamStarted: () => started = true,
                initialWait: TimeSpan.FromSeconds(5));

            await writer;

            Assert.True(ok);
            Assert.True(started);
            Assert.Equal(StatusCodes.Status200OK, http.Response.StatusCode);
            Assert.Equal("none", http.Response.Headers["Accept-Ranges"].ToString());
            Assert.Equal(chunk1.Length + chunk2.Length, body.Length);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task StreamGrowingFileAsync_ServesNonZeroRangeAs206()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prog_range_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var partPath = Path.Combine(dir, "ep.mkv.part");
        var finalPath = Path.Combine(dir, "ep.mkv");
        try
        {
            var data = Encoding.ASCII.GetBytes("0123456789ABCDEFGHIJ");
            await File.WriteAllBytesAsync(partPath, data, TestContext.Current.CancellationToken);

            var http = new DefaultHttpContext();
            using var body = new MemoryStream();
            http.Response.Body = body;

            var ok = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                finalPath,
                Task.FromResult<string?>(null),
                http.Response,
                startOffset: 10,
                endOffset: 15,
                "test-range",
                NullLogger.Instance,
                CancellationToken.None,
                initialWait: TimeSpan.FromSeconds(2),
                seekWait: TimeSpan.FromSeconds(2));

            Assert.True(ok);
            Assert.Equal(StatusCodes.Status206PartialContent, http.Response.StatusCode);
            Assert.Equal("bytes 10-15/*", http.Response.Headers["Content-Range"].ToString());
            Assert.Equal("ABCDEF", Encoding.ASCII.GetString(body.ToArray()));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task StreamGrowingFileAsync_ReturnsFalseWhenWriterFailsWithoutData()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prog_fail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var partPath = Path.Combine(dir, "ep.mkv.part");
        var finalPath = Path.Combine(dir, "ep.mkv");
        try
        {
            var http = new DefaultHttpContext();
            using var body = new MemoryStream();
            http.Response.Body = body;

            var ok = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                finalPath,
                Task.FromResult<string?>(null),
                http.Response,
                0,
                null,
                "test-fail",
                NullLogger.Instance,
                CancellationToken.None,
                initialWait: TimeSpan.FromSeconds(2));

            Assert.False(ok);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task StreamGrowingFileAsync_AdvertisesBytesWhenFinalized()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prog_final_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var partPath = Path.Combine(dir, "ep.mkv.part");
        var finalPath = Path.Combine(dir, "ep.mkv");
        try
        {
            var data = new byte[20000];
            Array.Fill<byte>(data, (byte)'B');
            await File.WriteAllBytesAsync(finalPath, data, TestContext.Current.CancellationToken);

            var http = new DefaultHttpContext();
            using var body = new MemoryStream();
            http.Response.Body = body;

            var ok = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                finalPath,
                Task.FromResult<string?>(finalPath),
                http.Response,
                0,
                null,
                "test-final",
                NullLogger.Instance,
                CancellationToken.None,
                initialWait: TimeSpan.FromSeconds(2));

            Assert.True(ok);
            Assert.Equal(StatusCodes.Status200OK, http.Response.StatusCode);
            Assert.Equal("bytes", http.Response.Headers["Accept-Ranges"].ToString());
            Assert.Equal(data.Length, body.Length);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
