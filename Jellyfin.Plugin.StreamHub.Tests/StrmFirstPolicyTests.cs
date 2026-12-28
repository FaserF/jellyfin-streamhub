using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class StrmFirstPolicyTests
{
    [Theory]
    [InlineData(true, 1080, true, true, true, true, StrmFirstDecision.PreferStrm)]
    [InlineData(true, 2160, true, false, true, false, StrmFirstDecision.PreferStrm)]
    [InlineData(true, 1080, true, false, false, false, StrmFirstDecision.PreferStrm)]
    [InlineData(false, 1080, true, true, true, true, StrmFirstDecision.KeepMkvBrokenStrm)]
    [InlineData(true, 0, true, true, true, true, StrmFirstDecision.KeepMkvUnprobed)]
    [InlineData(true, 720, true, true, true, true, StrmFirstDecision.KeepMkvLowerRes)]
    [InlineData(true, 1080, false, true, true, true, StrmFirstDecision.KeepMkvMissingAudio)]
    [InlineData(true, 1080, true, false, true, true, StrmFirstDecision.KeepMkvMissingAudio)]
    public void EvaluateStrmOverMkvDecision_ShouldEnforceStrmFirstWithFallbackExceptions(
        bool strmReachable,
        int strmHeight,
        bool strmHasEn,
        bool strmHasDe,
        bool mkvHasEn,
        bool mkvHasDe,
        StrmFirstDecision expected)
    {
        var decision = StreamAutoUpgradeService.EvaluateStrmOverMkvDecision(
            strmReachable,
            strmHeight,
            strmHasEn,
            strmHasDe,
            mkvHasEn,
            mkvHasDe);

        decision.Should().Be(expected);
    }

    [Theory]
    [InlineData("/data/cloud_pool/tv/Dr. STONE", true)]
    [InlineData("/data/cloud_pool", true)]
    [InlineData("/data/merged/tv/Suits", true)]
    [InlineData("/opt/docker/data/media/cloud_pool/tv", true)]
    [InlineData("/data/tv/Suits", false)]
    [InlineData("/data/animekai/tv/Edens Zero", false)]
    [InlineData("", false)]
    public void IsCloudOrMergedPath_ShouldSkipDriveAndMergerfsMounts(string path, bool expected)
    {
        StreamAutoUpgradeService.IsCloudOrMergedPath(path).Should().Be(expected);
    }

    [Fact]
    public void CountStaleStrmsWithLocalVideo_ShouldReturnZeroForCloudPoolPaths()
    {
        StreamAutoUpgradeService.CountStaleStrmsWithLocalVideo("/data/cloud_pool/tv/NonExistent").Should().Be(0);
    }
}
