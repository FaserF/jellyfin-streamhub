using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class StreamHubPolicyGateTests
{
    [Fact]
    public void IsBelowMinYear_Blocks1981UnlessExplicitSeerrRequest()
    {
        var cfg = new PluginConfiguration { RecommendationMinYear = 2013, ConsumetMinYear = 0 };
        Assert.True(StreamHubPolicyGate.IsBelowMinYear(cfg, 1981, isExplicitSeerrRequest: false));
        Assert.False(StreamHubPolicyGate.IsBelowMinYear(cfg, 1981, isExplicitSeerrRequest: true));
        Assert.False(StreamHubPolicyGate.IsBelowMinYear(cfg, 2024, isExplicitSeerrRequest: false));
    }

    [Fact]
    public void IsExcluded_BlocksAcrossSlugTitleAndOriginalTitle()
    {
        var cfg = new PluginConfiguration { ConsumetExcludedShows = "ulysses 31, nineteen 19" };
        Assert.True(StreamHubPolicyGate.IsExcluded(cfg, "ulysses-31-123", "Some Title"));
        Assert.True(StreamHubPolicyGate.IsExcluded(cfg, "unknown-slug", "Nineteen 19"));
        Assert.False(StreamHubPolicyGate.IsExcluded(cfg, "the-apothecary-diaries", "Kusuriya no Hitorigoto"));
    }

    [Fact]
    public void UpgradeRank_PrefersHigherQualityAndRealDubOverSub()
    {
        var sub720 = new SourceAvailabilityMatch("s1", "streaming", "A", "1", "tv", true, ["720p"], ["jpn"], ["eng"], false, true, 12, 70);
        var dub1080 = new SourceAvailabilityMatch("s2", "indexer", "A", "2", "tv", true, ["1080p"], ["jpn", "eng"], ["eng"], true, true, 12, 85);
        var uhd2160 = new SourceAvailabilityMatch("s3", "indexer", "A", "3", "tv", true, ["2160p"], ["jpn"], ["eng"], false, true, 12, 90);

        Assert.True(UnifiedAvailabilityProviders.IsUpgradeOver(dub1080, "720p", currentHasDub: false));
        Assert.True(UnifiedAvailabilityProviders.IsUpgradeOver(uhd2160, "1080p", currentHasDub: true));
        Assert.False(UnifiedAvailabilityProviders.IsUpgradeOver(sub720, "1080p", currentHasDub: false));
    }

    [Fact]
    public void ShouldBlockYear_EnforcesConsumetMinYear2012Strictly()
    {
        var cfg = new PluginConfiguration { ConsumetMinYear = 2012, RecommendationMinYear = 0 };
        Assert.True(StreamHubPolicyGate.ShouldBlockYear(cfg, 1981, isExplicitSeerrRequest: false, blockUnknownYear: false));
        Assert.True(StreamHubPolicyGate.ShouldBlockYear(cfg, 2006, isExplicitSeerrRequest: false, blockUnknownYear: false));
        Assert.False(StreamHubPolicyGate.ShouldBlockYear(cfg, 2012, isExplicitSeerrRequest: false, blockUnknownYear: true));
        Assert.False(StreamHubPolicyGate.ShouldBlockYear(cfg, 2026, isExplicitSeerrRequest: false, blockUnknownYear: true));
        Assert.True(StreamHubPolicyGate.ShouldBlockYear(cfg, null, isExplicitSeerrRequest: false, blockUnknownYear: true));
        Assert.False(StreamHubPolicyGate.ShouldBlockYear(cfg, null, isExplicitSeerrRequest: false, blockUnknownYear: false));
        Assert.False(StreamHubPolicyGate.ShouldBlockYear(cfg, 2006, isExplicitSeerrRequest: true, blockUnknownYear: true));
    }
}
