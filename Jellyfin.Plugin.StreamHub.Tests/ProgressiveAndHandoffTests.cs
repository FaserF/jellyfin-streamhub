using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class ProgressiveAndHandoffTests
{
    [Fact]
    public void StreamCacheEventHub_TracksSequenceAndSnapshot()
    {
        StreamCacheEventHub.ResetForTest();

        StreamCacheEventHub.NotifyStarted("hianime_9809", "hianime", "9809");
        StreamCacheEventHub.NotifyReady("hianime_9809", "hianime", "9809", "/tmp/9809.mkv", 2048);
        StreamCacheEventHub.NotifyPrewarm("hianime_9809", "hianime", "9809");

        var (latest, all) = StreamCacheEventHub.GetEventsSince(0);
        latest.Should().Be(3);
        all.Should().HaveCount(3);
        all[0].EventType.Should().Be("cache_started");
        all[1].EventType.Should().Be("cache_ready");
        all[1].SizeBytes.Should().Be(2048);
        all[2].EventType.Should().Be("next_episode_prewarm");

        var (_, newer) = StreamCacheEventHub.GetEventsSince(1);
        newer.Should().HaveCount(2);
    }

    [Fact]
    public void PrewarmThreshold_AndSessionMatching_WorkCorrectly()
    {
        var runtime = TimeSpan.FromMinutes(24).Ticks;
        ConsumetPlaybackGuardService.ShouldTriggerPrewarm(runtime, TimeSpan.FromMinutes(17).Ticks).Should().BeFalse();
        ConsumetPlaybackGuardService.ShouldTriggerPrewarm(runtime, TimeSpan.FromMinutes(18).Ticks).Should().BeTrue();
        ConsumetPlaybackGuardService.ShouldTriggerPrewarm(TimeSpan.FromMinutes(1).Ticks, TimeSpan.FromSeconds(59).Ticks).Should().BeFalse();

        var ev = new StreamPlaybackEvent(1, "cache_ready", "hianime_9809_dub", "hianime", "9809", "/tmp/9809.mkv", 1024, DateTimeOffset.UtcNow);
        ConsumetPlaybackGuardService.SessionMatchesCacheEvent("http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/9809.mkv", null, ev).Should().BeTrue();
        ConsumetPlaybackGuardService.SessionMatchesCacheEvent("http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/1234.mkv", null, ev).Should().BeFalse();

        var (prov, ep) = ConsumetPlaybackGuardService.ExtractProviderAndEpisode("http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/9809.mkv?category=dub", null);
        prov.Should().Be("hianime");
        ep.Should().Be("9809");
    }

    [Fact]
    public async Task StreamGrowingFileAsync_StreamsOpenEndedRangeBeyondInitialLength()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-prog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        var partPath = Path.Combine(tmpDir, "ep.mkv.part");
        var finalPath = Path.Combine(tmpDir, "ep.mkv");
        try
        {
            var chunk1 = new byte[32 * 1024];
            Array.Fill(chunk1, (byte)'A');
            var chunk2 = new byte[32 * 1024];
            Array.Fill(chunk2, (byte)'B');
            await File.WriteAllBytesAsync(partPath, chunk1, TestContext.Current.CancellationToken);

            var tcs = new TaskCompletionSource<string?>();
            var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writer = Task.Run(
                async () =>
                {
                    await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                    await Task.Delay(50, TestContext.Current.CancellationToken);
                    await using (var fs = new FileStream(partPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        await fs.WriteAsync(chunk2, TestContext.Current.CancellationToken);
                        await fs.FlushAsync(TestContext.Current.CancellationToken);
                    }

                    File.Move(partPath, finalPath, overwrite: true);
                    tcs.SetResult(finalPath);
                },
                TestContext.Current.CancellationToken);

            var ctx = new DefaultHttpContext();
            using var body = new MemoryStream();
            ctx.Response.Body = body;

            var ok = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                finalPath,
                tcs.Task,
                ctx.Response,
                startOffset: 1024,
                endOffset: null,
                label: "test-ep",
                logger: NullLogger.Instance,
                cancellationToken: CancellationToken.None,
                onStreamStarted: () => startedTcs.TrySetResult());

            await writer;
            ok.Should().BeTrue();
            ctx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
            ctx.Response.ContentLength.Should().BeNull();
            body.Length.Should().Be(chunk1.Length + chunk2.Length);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
            {
                Directory.Delete(tmpDir, recursive: true);
            }
        }
    }
}
