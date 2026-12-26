using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class UnifiedAvailabilityServiceTests
{
    [Fact]
    public void ParseReleaseSignals_DoesNotTreatMultiSubEngGerAsDub()
    {
        var (qualities, audio, hasDub, hasSub) = UnifiedAvailabilityService.ParseReleaseSignals(
            "[Erai-raws] Saikyou Tank no Meikyuu Kouryaku - 12 [1080p][HEVC][Multiple Subtitle] [ENG][POR-BR][GER][RUS]");

        Assert.Contains("1080p", qualities);
        Assert.False(hasDub);
        Assert.True(hasSub);
        Assert.Equal(["jpn"], audio);
    }

    [Fact]
    public void ParseReleaseSignals_DetectsRealDualAudioAndQuality()
    {
        var (qualities, audio, hasDub, hasSub) = UnifiedAvailabilityService.ParseReleaseSignals(
            "Some.Anime.S01E01.1080p.WEB-DL.Dual-Audio.Multi-Sub");

        Assert.Contains("1080p", qualities);
        Assert.True(hasDub);
        Assert.True(hasSub);
        Assert.Contains("jpn", audio);
        Assert.Contains("eng", audio);
    }

    [Fact]
    public void ComputeAggregateSeerrStatus_FollowsSeerrConvention()
    {
        var libAvail = new SourceAvailabilityMatch("jellyfin", "library", "Show", "1", "tv", true, [], [], [], false, true, 12, 100);
        Assert.Equal(SeerrMediaStatus.Available, UnifiedAvailabilityService.ComputeAggregateSeerrStatus([libAvail]));

        var indexerOnly = new SourceAvailabilityMatch("NZBgeek", "indexer", "Show", null, "tv", true, ["1080p"], ["jpn"], [], false, true, 12, 60);
        Assert.Equal(SeerrMediaStatus.Processing, UnifiedAvailabilityService.ComputeAggregateSeerrStatus([indexerOnly]));

        var pendingOnly = new SourceAvailabilityMatch("seerr", "seerr", "Show", "2", "tv", false, [], [], [], false, false, null, 65);
        Assert.Equal(SeerrMediaStatus.Pending, UnifiedAvailabilityService.ComputeAggregateSeerrStatus([pendingOnly]));

        Assert.Equal(SeerrMediaStatus.Unknown, UnifiedAvailabilityService.ComputeAggregateSeerrStatus([]));
    }
}
