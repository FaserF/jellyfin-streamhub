using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class MkvValidationTests
{
    [Fact]
    public void ParseFfprobeDurations_DetectsTruncatedVideoWithFullSubtitle()
    {
        const string sample = """
            [STREAM]
            codec_type=video
            duration=N/A
            TAG:DURATION=00:07:52.097000000
            [/STREAM]
            [STREAM]
            codec_type=audio
            duration=N/A
            TAG:DURATION=00:07:52.100000000
            [/STREAM]
            [STREAM]
            codec_type=subtitle
            duration=N/A
            TAG:DURATION=00:25:29.994000000
            [/STREAM]
            [FORMAT]
            duration=1529.994000
            [/FORMAT]
            """;

        var (videoSec, formatSec) = MkvDualAudioHelper.ParseFfprobeDurations(sample);
        Assert.InRange(videoSec, 472.0, 472.2);
        Assert.InRange(formatSec, 1529.9, 1530.1);
        Assert.True(videoSec < formatSec * 0.90);
    }

    [Fact]
    public void ParseFfprobeDurations_AcceptsCompleteVideo()
    {
        const string sample = """
            [STREAM]
            codec_type=video
            duration=N/A
            TAG:DURATION=00:26:01.143000000
            [/STREAM]
            [FORMAT]
            duration=1561.143000
            [/FORMAT]
            """;

        var (videoSec, formatSec) = MkvDualAudioHelper.ParseFfprobeDurations(sample);
        Assert.InRange(videoSec, 1561.0, 1561.2);
        Assert.InRange(formatSec, 1561.0, 1561.2);
        Assert.True(videoSec >= formatSec * 0.90);
    }

    [Fact]
    public void ParseFfprobeDurations_ReturnsZeroWhenNoVideoStream()
    {
        const string sample = """
            [STREAM]
            codec_type=subtitle
            TAG:DURATION=00:25:29.994000000
            [/STREAM]
            [FORMAT]
            duration=1529.994000
            [/FORMAT]
            """;

        var (videoSec, _) = MkvDualAudioHelper.ParseFfprobeDurations(sample);
        Assert.Equal(0, videoSec);
    }

    [Fact]
    public void ParseFfprobeDurationsWithAudio_DetectsIntroAudioSkew()
    {
        const string sample = """
            [STREAM]
            codec_type=video
            TAG:DURATION=00:23:40.000000000
            [/STREAM]
            [STREAM]
            codec_type=audio
            TAG:DURATION=00:23:40.100000000
            [/STREAM]
            [STREAM]
            codec_type=audio
            TAG:DURATION=00:23:43.800000000
            [/STREAM]
            [FORMAT]
            duration=1423.800000
            [/FORMAT]
            """;

        var (videoSec, _, audioList) = MkvDualAudioHelper.ParseFfprobeDurationsWithAudio(sample);
        Assert.Equal(2, audioList.Count);
        Assert.True(MkvDualAudioHelper.HasAudioVideoDurationSkew(videoSec, audioList, out var skewed));
        Assert.InRange(skewed, 1423.7, 1423.9);
    }

    [Fact]
    public void HasAudioVideoDurationSkew_AllowsNormalHlsAudioPadding()
    {
        var ok = MkvDualAudioHelper.HasAudioVideoDurationSkew(1421.1, new[] { 1420.1 }, out _);
        Assert.False(ok);
    }

    [Fact]
    public void PruneCache_EnforcesMaxFilesMaxBytesAndStalePartCleanup()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"streamhub-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var stalePart = Path.Combine(dir, "failed.mkv.part");
            File.WriteAllBytes(stalePart, new byte[16]);
            File.SetLastWriteTimeUtc(stalePart, DateTime.UtcNow.AddMinutes(-5));

            var now = DateTime.UtcNow;
            for (var i = 1; i <= 5; i++)
            {
                var p = Path.Combine(dir, $"ep{i}.mkv");
                File.WriteAllBytes(p, new byte[1024]);
                File.SetLastAccessTimeUtc(p, now.AddMinutes(-10 + i));
            }

            // Cap at 4 files and 2500 bytes -> keeps only the 2 newest (ep5, ep4 = 2048 bytes <= 2500).
            MkvDualAudioHelper.PruneCache(dir, maxFiles: 4, maxBytes: 2500);

            Assert.False(File.Exists(stalePart));
            Assert.True(File.Exists(Path.Combine(dir, "ep5.mkv")));
            Assert.True(File.Exists(Path.Combine(dir, "ep4.mkv")));
            Assert.False(File.Exists(Path.Combine(dir, "ep3.mkv")));
            Assert.False(File.Exists(Path.Combine(dir, "ep2.mkv")));
            Assert.False(File.Exists(Path.Combine(dir, "ep1.mkv")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConsumetNegativeCache_BlocksRepeatedLookupsAfterFailure()
    {
        MkvRemuxHelper.ClearConsumetNegativeCache();
        Assert.False(MkvRemuxHelper.IsInConsumetNegativeCache("hianime", "99999", "dub"));

        MkvRemuxHelper.MarkConsumetFailure("hianime", "99999", "dub");
        Assert.True(MkvRemuxHelper.IsInConsumetNegativeCache("hianime", "99999", "dub"));
        Assert.False(MkvRemuxHelper.IsInConsumetNegativeCache("hianime", "99999", "sub"));
        MkvRemuxHelper.ClearConsumetNegativeCache();
    }

    [Fact]
    public void ParseHiAnimeServerMapping_UnescapesJsonHtmlPayload()
    {
        var b64Sub = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("https://zokoanime.video/stream/mal/49891/6/sub"));
        var b64Dub = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("https://zokoanime.video/stream/mal/49891/6/dub"));
        var jsonPayload = $"{{\"status\":true,\"html\":\"<a data-hash=\\\"{b64Sub}\\\">S</a><a data-hash=\\\"{b64Dub}\\\">D</a>\"}}";

        var mapping = ConsumetDynamicDirectResolver.ParseHiAnimeServerMapping(jsonPayload);

        Assert.NotNull(mapping);
        Assert.Equal(49891, mapping.Value.MalId);
        Assert.Equal(6, mapping.Value.EpisodeNumber);
    }

    [Fact]
    public void DirectHostNegativeCache_BlocksAndClearsHost()
    {
        MkvRemuxHelper.ClearDirectHostNegativeCache();
        Assert.False(MkvRemuxHelper.IsDirectHostBlocked("hls.dramahot.top"));

        MkvRemuxHelper.MarkDirectHostBlocked("hls.dramahot.top", TimeSpan.FromMinutes(15));
        Assert.True(MkvRemuxHelper.IsDirectHostBlocked("hls.dramahot.top"));
        Assert.True(MkvRemuxHelper.IsDirectHostBlocked("HLS.DRAMAHOT.TOP"));
        Assert.False(MkvRemuxHelper.IsDirectHostBlocked("example.com"));

        MkvRemuxHelper.ClearDirectHostNegativeCache();
        Assert.False(MkvRemuxHelper.IsDirectHostBlocked("hls.dramahot.top"));
    }

    [Fact]
    public void RewriteConsumetHlsPlaylist_RewritesInternalProxyUrlsToJellyfinRoute()
    {
        const string input = """
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aac",NAME="English",LANGUAGE="en",URI="http://consumet-proxy:3000/anime/hianime/stream/26629/variant.m3u8?category=dub&u=https%3A%2F%2Fexample.com%2Fen.m3u8"
            http://consumet-proxy:3000/anime/hianime/stream/26629/seg_0.ts?category=dub
            http://127.0.0.1:3000/anime/hianime/stream/26629/seg_1.ts?category=dub
            """;

        var output = MkvRemuxHelper.RewriteConsumetHlsPlaylist(input, "http://consumet-proxy:3000", "hianime", "26629");

        Assert.DoesNotContain("consumet-proxy:3000", output);
        Assert.DoesNotContain("127.0.0.1:3000", output);
        Assert.Contains("URI=\"/AnimeKai/ConsumetHls/hianime/26629/variant.m3u8?category=dub&u=", output);
        Assert.Contains("/AnimeKai/ConsumetHls/hianime/26629/seg_0.ts?category=dub", output);
        Assert.Contains("/AnimeKai/ConsumetHls/hianime/26629/seg_1.ts?category=dub", output);
    }
}
