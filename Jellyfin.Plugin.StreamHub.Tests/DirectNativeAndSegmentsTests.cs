using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class DirectNativeAndSegmentsTests
{
    [Fact]
    public void PluginConfiguration_ShouldDefaultToNativeDirectAndSegmentChaptersAndEnCreditsAndDexterOnDemand()
    {
        var cfg = new PluginConfiguration();
        cfg.PreferNativeDirectOverConsumet.Should().BeTrue();
        cfg.WriteMediaSegmentChapters.Should().BeTrue();
        cfg.ExtendAnimeOutroToEof.Should().BeTrue();
        cfg.AnimeOutroTailExtensionSeconds.Should().Be(90);
        cfg.TreatShortTrailingRegionsAsOutro.Should().BeFalse();
        cfg.ShortTrailingOutroMaxSeconds.Should().Be(5);
        cfg.Streaming.EnableDexterTrending.Should().BeFalse();
    }

    [Theory]
    [InlineData("https://jellyfin.example.com/AnimeKai/Stream/consumet/hianime/2928.mkv", true)]
    [InlineData("https://jellyfin.example.com/StreamHub/Stream/consumet/hianime/123.mkv", true)]
    [InlineData("http://consumet-proxy:3000/anime/hianime/watch/abc", true)]
    [InlineData("http://consumet-proxy:3000/anime/hianime/stream/55105", true)]
    [InlineData("https://jellyfin.example.com/StreamHub/DirectStream/anime?aniListId=1&ep=1", false)]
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
    public void AnimeKaiNfoReader_ShouldResolveAndApplyRegularTvStrmNfoWithoutLocking()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "streamhub-nfo-test-" + Guid.NewGuid().ToString("N"));
        var seasonDir = Path.Combine(tempRoot, "tv", "The Ramparts of Ice (2026)", "Season 01");
        Directory.CreateDirectory(seasonDir);
        try
        {
            var strmPath = Path.Combine(seasonDir, "The Ramparts of Ice (2026) - S01E01 - Lines and Walls.strm");
            var nfoPath = Path.ChangeExtension(strmPath, ".nfo");
            File.WriteAllText(strmPath, "https://example.com/stream");
            File.WriteAllText(nfoPath, AnimeNfoBuilder.BuildEpisodeNfo(
                title: "Lines and Walls",
                showTitle: "The Ramparts of Ice",
                seasonNumber: 1,
                episodeNumber: 1,
                plot: "Koyuki makes faces in a mirror.",
                thumbUrl: null));

            var resolved = Jellyfin.Plugin.StreamHub.Providers.AnimeKaiNfoReader.ResolveNfoPath(
                strmPath,
                typeof(MediaBrowser.Controller.Entities.TV.Episode));
            resolved.Should().Be(nfoPath);

            var ep = new MediaBrowser.Controller.Entities.TV.Episode
            {
                Path = strmPath,
                Name = "The Ramparts of Ice",
                IsLocked = true
            };
            var changed = Jellyfin.Plugin.StreamHub.Providers.AnimeKaiNfoReader.ApplyNfoToItem(ep, nfoPath);
            changed.Should().BeTrue();
            ep.ParentIndexNumber.Should().Be(1);
            ep.IndexNumber.Should().Be(1);
            ep.Name.Should().Be("Lines and Walls");
            ep.IsLocked.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
