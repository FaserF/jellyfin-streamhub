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
}
