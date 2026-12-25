using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class LockPolicyTests
{
    [Fact]
    public void ShouldLockItem_RegularInternalItems_AlwaysFalse()
    {
        LockPolicyHelper.ShouldLockItem(isFanEdit: false, hasValidTitle: true, hasValidPlot: true, isEpisode: true, seasonNumber: 2, episodeNumber: 10)
            .Should().BeFalse();
        LockPolicyHelper.ShouldLockItem(isFanEdit: false, hasValidTitle: true, hasValidPlot: true, isEpisode: false)
            .Should().BeFalse();
    }

    [Fact]
    public void ShouldLockItem_FanEditEpisode_RequiresTitlePlotAndNumbers()
    {
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: true, isEpisode: true, seasonNumber: 1, episodeNumber: 5)
            .Should().BeTrue();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: true, isEpisode: true, seasonNumber: 0, episodeNumber: 1)
            .Should().BeTrue();

        // Missing season/episode, plot, or title must never lock
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: true, isEpisode: true, seasonNumber: null, episodeNumber: 5)
            .Should().BeFalse();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: true, isEpisode: true, seasonNumber: 1, episodeNumber: null)
            .Should().BeFalse();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: true, isEpisode: true, seasonNumber: 1, episodeNumber: 0)
            .Should().BeFalse();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: false, isEpisode: true, seasonNumber: 1, episodeNumber: 5)
            .Should().BeFalse();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: false, hasValidPlot: true, isEpisode: true, seasonNumber: 1, episodeNumber: 5)
            .Should().BeFalse();
    }

    [Fact]
    public void ShouldLockItem_FanEditMovieOrSeries_RequiresTitleAndPlot()
    {
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: true, isEpisode: false)
            .Should().BeTrue();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: true, hasValidPlot: false, isEpisode: false)
            .Should().BeFalse();
        LockPolicyHelper.ShouldLockItem(isFanEdit: true, hasValidTitle: false, hasValidPlot: true, isEpisode: false)
            .Should().BeFalse();
    }
}
