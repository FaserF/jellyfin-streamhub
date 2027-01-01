using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class AnimeGapFillAndFallbackTests
{
    [Fact]
    public void BuildConsumetUrls_ShouldUseSearchAndInfoEndpoints()
    {
        AnimeGapFillService.BuildConsumetSearchUrl("http://consumet-proxy:3000/", "hianime", "Blue Box Season 2")
            .Should().Be("http://consumet-proxy:3000/anime/hianime/search/Blue%20Box%20Season%202");

        AnimeGapFillService.BuildConsumetInfoUrl("http://consumet-proxy:3000/", "hianime", "blue-box-season-2-7182")
            .Should().Be("http://consumet-proxy:3000/anime/hianime/info/blue-box-season-2-7182");
    }

    [Theory]
    [InlineData("Blue Box", "Blue Box", 1)]
    [InlineData("Blue Box Season 2", "Blue Box", 2)]
    [InlineData("Blue Box: Season 3", "Blue Box", 3)]
    [InlineData("The Apothecary Diaries 2nd Season", "The Apothecary Diaries", 2)]
    [InlineData("Kusuriya no Hitorigoto 3rd Season", "Kusuriya no Hitorigoto", 3)]
    [InlineData("Mob Psycho 100 S2", "Mob Psycho 100", 2)]
    public void ParseSeasonAndBaseTitle_ShouldExtractBaseAndSeason(string raw, string expectedBase, int expectedSeason)
    {
        var (baseTitle, season) = AnimeGapFillService.ParseSeasonAndBaseTitle(raw);
        baseTitle.Should().Be(expectedBase);
        season.Should().Be(expectedSeason);
    }

    [Fact]
    public void IsMatchingSeriesTitle_ShouldMatchSplitSeasonsAndRejectUnrelatedOrMovies()
    {
        AnimeGapFillService.IsMatchingSeriesTitle("Blue Box", "Blue Box", "Ao no Hako").Should().BeTrue();
        AnimeGapFillService.IsMatchingSeriesTitle("Blue Box Season 2", "Blue Box", "Ao no Hako").Should().BeTrue();
        AnimeGapFillService.IsMatchingSeriesTitle("Ao no Hako 2nd Season", "Blue Box", "Ao no Hako").Should().BeTrue();

        AnimeGapFillService.IsMatchingSeriesTitle("Black Clover Season 2", "Blue Box", "Ao no Hako").Should().BeFalse();
        AnimeGapFillService.IsMatchingSeriesTitle("One Piece", "Blue Box", "Ao no Hako").Should().BeFalse();
        AnimeGapFillService.IsMatchingSeriesTitle("Blue Box Movie", "Blue Box", "Ao no Hako").Should().BeFalse();
        AnimeGapFillService.IsMatchingSeriesTitle("Blue Box Recap", "Blue Box", "Ao no Hako").Should().BeFalse();
    }

    [Fact]
    public void ResolveEpisodeSeasonAndNumber_ShouldUseMatchedSeasonWhenEpisodeSeasonMissing()
    {
        var ep = new ConsumetEpisode { Id = "ep-10", Number = 10, Title = "Episode 10" };
        AnimeGapFillService.ResolveEpisodeSeasonAndNumber(ep, defaultSeason: 2).Should().Be((2, 10));

        var special = new ConsumetEpisode { Id = "sp-1", Number = 1, SeasonNumber = 0, IsFiller = false };
        AnimeGapFillService.ResolveEpisodeSeasonAndNumber(special, defaultSeason: 2).Should().Be((0, 1));
    }

    [Fact]
    public void ShouldCheckSeriesForGaps_ShouldDetectShortEndedSeason2()
    {
        var existing = new Dictionary<(int Season, int Episode), (string FilePath, bool HasEnglishAudio)>();
        for (var e = 1; e <= 25; e++) existing[(1, e)] = ($"S01E{e:D2}.strm", true);
        for (var e = 1; e <= 9; e++) existing[(2, e)] = ($"S02E{e:D2}.strm", true);

        AnimeGapFillService.ShouldCheckSeriesForGaps(
            SeriesStatus.Ended,
            existing,
            enableEnDubSupplement: false,
            enableSpecialsFill: false).Should().BeTrue();
    }

    [Fact]
    public void ShouldCheckSeriesForGaps_ShouldSkipCompleteEndedSeriesWhenDubAndSpecialsDisabled()
    {
        var existing = new Dictionary<(int Season, int Episode), (string FilePath, bool HasEnglishAudio)>();
        for (var e = 1; e <= 25; e++) existing[(1, e)] = ($"S01E{e:D2}.strm", true);
        for (var e = 1; e <= 12; e++) existing[(2, e)] = ($"S02E{e:D2}.strm", true);

        AnimeGapFillService.ShouldCheckSeriesForGaps(
            SeriesStatus.Ended,
            existing,
            enableEnDubSupplement: false,
            enableSpecialsFill: false).Should().BeFalse();
    }
}
