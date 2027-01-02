using System.Collections.Generic;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class ConsumetAudioDedupAndLiveTests
{
    [Theory]
    [InlineData("47de79b39e6471a7b10a93cae8a202eb", "47DE79B39E6471A7B10A93CAE8A202EB", true)]
    [InlineData("47de79b39e6471a7b10a93cae8a202eb", "d6c0ad4d1ac0a39fc92eecea3e26edfa", false)]
    [InlineData(null, "47de79b39e6471a7b10a93cae8a202eb", false)]
    [InlineData("47de79b39e6471a7b10a93cae8a202eb", "", false)]
    [InlineData("   ", "   ", false)]
    public void AreAudioTrackHashesIdentical_ComparesNormalizedMd5(string? a, string? b, bool expected)
    {
        MkvDualAudioHelper.AreAudioTrackHashesIdentical(a, b).Should().Be(expected);
    }

    [Fact]
    public void SelectBestVariantUrl_PicksHighestBandwidthAndResolvesRelativeUri()
    {
        const string master = """
            #EXTM3U
            #EXT-X-VERSION:4
            #EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=640x360
            360/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=5300000,RESOLUTION=1920x1080
            1080/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3000000,RESOLUTION=1280x720
            720/index.m3u8
            """;

        MkvDualAudioHelper.SelectBestVariantUrl("https://cdn.example.com/p/master.m3u8?v=1", master)
            .Should().Be("https://cdn.example.com/p/1080/index.m3u8");
    }

    [Fact]
    public void SelectProbeSegmentUrl_PicksIndexTwoWhenAtLeastThreeSegments()
    {
        const string playlist = """
            #EXTM3U
            #EXTINF:10.0,
            seg_00000.ts
            #EXTINF:10.0,
            seg_00001.ts
            #EXTINF:10.0,
            seg_00002.ts
            #EXTINF:10.0,
            seg_00003.ts
            """;

        MkvDualAudioHelper.SelectProbeSegmentUrl("https://cdn.example.com/p/1080/index.m3u8", playlist)
            .Should().Be("https://cdn.example.com/p/1080/seg_00002.ts");
    }

    [Fact]
    public void SelectProbeSegmentUrl_FallsBackToFirstSegmentWhenShortPlaylist()
    {
        const string playlist = """
            #EXTM3U
            #EXTINF:10.0,
            https://segs.example.com/a/seg_0.ts
            #EXTINF:10.0,
            https://segs.example.com/a/seg_1.ts
            """;

        MkvDualAudioHelper.SelectProbeSegmentUrl("https://cdn.example.com/p/1080/index.m3u8", playlist)
            .Should().Be("https://segs.example.com/a/seg_0.ts");
    }

    [Fact]
    public void BuildFfmpegProcessStartInfo_LivePipe_OmitsAltAudioAndMapsSingleTrack()
    {
        var psi = MkvRemuxHelper.BuildFfmpegProcessStartInfo(
            streamUrl: "https://cdn.example.com/dub/master.m3u8",
            altAudioUrl: "https://cdn.example.com/sub/master.m3u8",
            category: "dub",
            subs: new List<ConsumetSubtitle>(),
            bestVideoIdx: 0,
            audioTracks: new List<(string, string)>(),
            outputTarget: "pipe:1",
            isPipe: true,
            isYtDub: false);

        psi.ArgumentList.Should().NotContain("https://cdn.example.com/sub/master.m3u8");
        psi.ArgumentList.Should().Contain("0:a:0?");
        psi.ArgumentList.Should().NotContain(a => a.StartsWith("1:"));
        psi.ArgumentList.Should().NotContain("-metadata:s:a:1");
    }

    [Fact]
    public void BuildFfmpegProcessStartInfo_LivePipe_LimitsMultiTrackMasterToSingleAudio()
    {
        var tracks = new List<(string LangCode, string Title)>
        {
            ("jpn", "Japanese"),
            ("eng", "English")
        };

        var psi = MkvRemuxHelper.BuildFfmpegProcessStartInfo(
            streamUrl: "https://cdn.example.com/dual/master.m3u8",
            altAudioUrl: null,
            category: "dub",
            subs: new List<ConsumetSubtitle>(),
            bestVideoIdx: 0,
            audioTracks: tracks,
            outputTarget: "pipe:1",
            isPipe: true,
            isYtDub: false);

        psi.ArgumentList.Should().Contain("0:a:1?");
        psi.ArgumentList.Should().NotContain("0:a:0?");
        psi.ArgumentList.Should().Contain("language=eng");
        psi.ArgumentList.Should().NotContain("-metadata:s:a:1");
    }

    [Fact]
    public void BuildFfmpegProcessStartInfo_CachedDualAudio_MapsBestAltVariantWithEngAndJpn()
    {
        var psi = MkvRemuxHelper.BuildFfmpegProcessStartInfo(
            streamUrl: "http://consumet-proxy:3000/dub/master.m3u8",
            altAudioUrl: "http://127.0.0.1:8096/AnimeKai/DirectProxy?u=sub",
            category: "dub",
            subs: new List<ConsumetSubtitle>(),
            bestVideoIdx: 0,
            audioTracks: new List<(string, string)>(),
            outputTarget: "/tmp/out.mkv.part",
            isPipe: false,
            isYtDub: false,
            altBestVideoIdx: 2);

        psi.ArgumentList.Should().Contain("http://127.0.0.1:8096/AnimeKai/DirectProxy?u=sub");
        psi.ArgumentList.Should().Contain("0:a:0?");
        psi.ArgumentList.Should().Contain("1:p:2:a:0?");
        psi.ArgumentList.Should().Contain("language=eng");
        psi.ArgumentList.Should().Contain("language=jpn");
        psi.ArgumentList.Should().Contain("title=English (Dub)");
        psi.ArgumentList.Should().Contain("title=Japanese");
    }

    [Fact]
    public void BuildFfmpegProcessStartInfo_SubOnlyFallback_LabelsSingleTrackJapanese()
    {
        var psi = MkvRemuxHelper.BuildFfmpegProcessStartInfo(
            streamUrl: "http://127.0.0.1:8096/AnimeKai/DirectProxy?u=jpn",
            altAudioUrl: null,
            category: "sub",
            subs: new List<ConsumetSubtitle>(),
            bestVideoIdx: 2,
            audioTracks: new List<(string, string)>(),
            outputTarget: "/tmp/out.mkv.part",
            isPipe: false,
            isYtDub: false);

        psi.ArgumentList.Should().Contain("language=jpn");
        psi.ArgumentList.Should().Contain("title=Japanese");
        psi.ArgumentList.Should().NotContain("language=eng");
        psi.ArgumentList.Should().NotContain("-metadata:s:a:1");
    }

    [Fact]
    public void ParseHlsPlaylistDurationSeconds_SumsExtInfDurations()
    {
        const string playlist = """
            #EXTM3U
            #EXT-X-VERSION:3
            #EXTINF:14.84,
            seg_0.ts
            #EXTINF:1.68,
            seg_1.ts
            #EXTINF:9.52,
            seg_2.ts
            """;

        MkvDualAudioHelper.ParseHlsPlaylistDurationSeconds(playlist)
            .Should().BeApproximately(26.04, 0.001);
        MkvDualAudioHelper.ParseHlsPlaylistDurationSeconds("#EXTM3U\n").Should().BeNull();
    }

    [Theory]
    [InlineData(1420.1, 1417.5, false)]
    [InlineData(1420.1, 1418.5, true)]
    [InlineData(null, 1417.5, true)]
    [InlineData(1420.1, null, true)]
    public void IsAltAudioDurationCompatible_EnforcesMaxDelta(double? primary, double? alt, bool expected)
    {
        MkvDualAudioHelper.IsAltAudioDurationCompatible(primary, alt).Should().Be(expected);
    }
}
