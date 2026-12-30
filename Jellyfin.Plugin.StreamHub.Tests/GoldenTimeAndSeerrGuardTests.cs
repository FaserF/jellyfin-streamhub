using System.Collections.Generic;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class GoldenTimeAndSeerrGuardTests
{
    [Theory]
    [InlineData(true, true, 2008, 2012, false)]   // Subscribed Golgo 13 (2008) must never be skipped
    [InlineData(true, true, 1987, 2012, false)]   // Subscribed Elf 17 (1987) must never be skipped
    [InlineData(true, true, null, 2012, false)]   // Subscribed show with unknown year must never be skipped
    [InlineData(true, false, 2008, 2012, true)]   // Non-subscribed trending show before MinYear is skipped
    [InlineData(true, false, null, 2012, true)]   // Non-subscribed trending show with unknown year is skipped
    [InlineData(true, false, 2013, 2012, false)]  // Non-subscribed Golden Time (2013) >= MinYear is allowed
    [InlineData(false, false, 1990, 2012, false)] // MinYear disabled (0) allows everything
    public void ShouldSkipTrendingMinYear_NeverBlocksSubscribedShows(
        bool requiresYearCheck,
        bool isSubscribed,
        int? resolvedYear,
        int minYear,
        bool expectedSkip)
    {
        SeerrRequestGuard.ShouldSkipTrendingMinYear(requiresYearCheck, isSubscribed, resolvedYear, minYear)
            .Should().Be(expectedSkip);
    }

    [Theory]
    [InlineData("/data/tv/Golden Time (2013)", "foo-1,golden-time-405,bar-2", true)]
    [InlineData("Golden Time (2013)", "golden-time-405", true)]
    [InlineData("/data/tv/Golgo 13 (2008)", "golgo-13-4613", true)]
    [InlineData("/data/tv/Nineteen 19 (1990)", "nineteen-19-10032", true)]
    [InlineData("/data/tv/Unrelated Show (2025)", "golden-time-405", false)]
    [InlineData("/data/tv/Golden Time (2013)", "", false)]
    public void IsSubscribedFolder_MatchesConsumetSubscribedSlugs(
        string folderPathOrName,
        string subscribedCsv,
        bool expected)
    {
        SeerrRequestGuard.IsSubscribedFolder(folderPathOrName, subscribedCsv)
            .Should().Be(expected);
    }

    [Fact]
    public void IsExcludedDirectAnime_AllowsPreMinYearWhenMinYearIsZeroForExplicitRequests()
    {
        var oldAnime = new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(
            Id: 4613,
            Title: "Golgo 13",
            Aliases: [],
            Year: 2008,
            Overview: string.Empty,
            Image: null,
            Duration: 24,
            IsAdult: false,
            Genres: []);

        DirectArrHelper.IsExcludedDirectAnime(oldAnime, "4613", 1, minYear: 0, new HashSet<string>())
            .Should().BeFalse();
        DirectArrHelper.IsExcludedDirectAnime(oldAnime, "4613", 1, minYear: 2012, new HashSet<string>())
            .Should().BeTrue();
    }

    [Fact]
    public void RankAndFilterSeasonCandidates_SelectsSeason1OverLaterSeasonsAndSpecials()
    {
        static Jellyfin.Plugin.StreamHub.Features.Streaming.Anime Mk(int id, string title, int year) =>
            new(id, title, [], year, string.Empty, null, 24, false, []);

        var items = new[]
        {
            Mk(11665, "Natsume's Book of Friends Season 4", 2012),
            Mk(21710, "Natsume's Book of Friends Season 5", 2016),
            Mk(188619, "Natsume Yuujinchou × Kumamoto-ken: Hitoyoshi Kuma de no Yasashii Jikan", 2024),
            Mk(4081, "Natsume's Book of Friends", 2008)
        };

        var s1 = DirectArrHelper.RankAndFilterSeasonCandidates(items, "Natsume's Book of Friends", 1);
        s1.Should().NotBeEmpty();
        s1[0].Id.Should().Be(4081);
        s1.Should().NotContain(a => a.Id == 11665 || a.Id == 21710);

        var s4 = DirectArrHelper.RankAndFilterSeasonCandidates(items, "Natsume's Book of Friends", 4);
        s4.Should().NotBeEmpty();
        s4[0].Id.Should().Be(11665);
        s4.Should().NotContain(a => a.Id == 21710);

        // Live AniList variant: explicit "Season 1" must beat movie / side-story subtitles
        var liveItems = new[]
        {
            Mk(12345, "Natsume's Book of Friends: Nyanko-sensei & The First Errand", 2013),
            Mk(99999, "Natsume's Book of Friends the Movie: Ephemeral Bond", 2018),
            Mk(88888, "Natsume Yuujinchou Go Tokubetsu-hen", 2017),
            Mk(4081, "Natsume's Book of Friends Season 1", 2008)
        };
        var liveS1 = DirectArrHelper.RankAndFilterSeasonCandidates(liveItems, "Natsume's Book of Friends", 1);
        liveS1[0].Id.Should().Be(4081);
    }
}
