using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class DirectNativeAndSegmentsTests
{
    [Fact]
    public void PluginConfiguration_ShouldDefaultToNativeDirectAndSkipMarkersOnlyAndDexterOnDemand()
    {
        var cfg = new PluginConfiguration();
        cfg.PreferNativeDirectOverConsumet.Should().BeTrue();
        cfg.WriteMediaSegmentChapters.Should().BeFalse();
        cfg.Streaming.EnableDexterTrending.Should().BeFalse();
    }

    [Theory]
    [InlineData("https://stream.fabiseitz.de/AnimeKai/Stream/consumet/hianime/2928.mkv", true)]
    [InlineData("https://stream.fabiseitz.de/StreamHub/Stream/consumet/hianime/123.mkv", true)]
    [InlineData("http://consumet-proxy:3000/anime/hianime/watch/abc", true)]
    [InlineData("http://consumet-proxy:3000/anime/hianime/stream/55105", true)]
    [InlineData("https://stream.fabiseitz.de/StreamHub/DirectStream/anime?aniListId=1&ep=1", false)]
    public void DirectStrmMigrationService_ShouldDetectAllConsumetUrlVariants(string url, bool expected)
    {
        DirectStrmMigrationService.IsConsumetStrmUrl(url).Should().Be(expected);
    }

    [Fact]
    public void AnimeKaiNfoReader_ShouldOnlyIdentifyFanEditsForLocking()
    {
        Jellyfin.Plugin.StreamHub.Providers.AbstractAnimeKaiLocalProvider<MediaBrowser.Controller.Entities.TV.Episode>.IsFanEditPath("/data/tv/One Pace/Season 01/ep1.strm").Should().BeTrue();
        Jellyfin.Plugin.StreamHub.Providers.AbstractAnimeKaiLocalProvider<MediaBrowser.Controller.Entities.TV.Episode>.IsFanEditPath("/data/tv/The Ramparts of Ice (2026)/Season 01/ep1.strm").Should().BeFalse();
    }

    [Theory]
    [InlineData("nineteen-19", "NINETEEN 19", true)]
    [InlineData("nineteen-19", "Nineteen 19", true)]
    [InlineData("nineteen-19", "nineteen-19-10032", true)]
    [InlineData("golgo-13", "Golgo 13 (2008)", true)]
    [InlineData("nana", "NANA (2006)", true)]
    [InlineData("nana", "Banana Fish", false)]
    [InlineData("nineteen-19", "Solo Leveling", false)]
    public void ConsumetLibraryHygieneHelper_ShouldMatchExcludedSlugAndTitleVariants(string token, string candidate, bool expected)
    {
        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsExcludedMatch(new[] { token }, candidate)
            .Should().Be(expected);
    }

    [Fact]
    public void AnimeNfoBuilder_ShouldNeverLockRegularSeriesOrEpisodeNfos()
    {
        var epNfo = AnimeNfoBuilder.BuildEpisodeNfo(
            title: "Lines and Walls",
            showTitle: "The Ramparts of Ice",
            seasonNumber: 1,
            episodeNumber: 1,
            plot: "Koyuki makes faces in a mirror.",
            thumbUrl: null);
        epNfo.Should().Contain("<lockdata>false</lockdata>");
        epNfo.Should().NotContain("<lockdata>true</lockdata>");

        var seriesNfo = AnimeNfoBuilder.BuildTvShowNfo(
            title: "The Ramparts of Ice",
            plot: "A valid plot.",
            tvdbId: "12345",
            year: 2026);
        seriesNfo.Should().Contain("<lockdata>false</lockdata>");
        seriesNfo.Should().NotContain("<lockdata>true</lockdata>");
    }
}
