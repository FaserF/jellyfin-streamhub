using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class EpisodeNumberRepairTests
{
    [Theory]
    [InlineData("/data/tv/Reincarnated as a Sword (2022)/Season 02/Reincarnated.as.a.Sword.S02E10.The.Princess.Inspires.Her.People.1080p.HIDIVE.WEB-DL.mkv", true, 2, 10)]
    [InlineData("/data/tv/Black Clover/Season 01/Black.Clover.S01E12.1080p.Blu-Ray.x265.mkv", true, 1, 12)]
    [InlineData("/data/tv/Show/Season 02/Show - S02E04 - Title.strm", true, 2, 4)]
    [InlineData("/data/tv/Show/Specials/Show - S00E01 - OVA.mkv", true, 0, 1)]
    [InlineData("/data/tv/Show/Season 01/RandomNameWithoutEpisodeTag.mkv", false, 0, 0)]
    public void TryParseSeasonEpisode_ShouldParseStandardAndSceneNames(string path, bool expectedOk, int expectedSeason, int expectedEp)
    {
        var ok = EpisodeNumberRepairHelper.TryParseSeasonEpisode(path, out var season, out var ep);
        ok.Should().Be(expectedOk);
        if (expectedOk)
        {
            season.Should().Be(expectedSeason);
            ep.Should().Be(expectedEp);
        }
    }
}
