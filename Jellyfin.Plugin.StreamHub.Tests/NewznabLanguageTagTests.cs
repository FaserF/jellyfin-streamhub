using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class NewznabLanguageTagTests
{
    [Fact]
    public void BuildConsumetReleaseTitle_ShouldNotClaimEnglishOrDualAudioWhenNoDub()
    {
        var ep = NewznabIndexerService.BuildConsumetReleaseTitle(
            "So What's Wrong with Getting Reborn as a Goblin?",
            season: 1,
            episode: 4,
            isMovie: false,
            year: "2026",
            hasDub: false);

        ep.Should().Contain("[STRM]");
        ep.Should().Contain("[Japanese][Multi-Sub]");
        ep.Should().NotContain("[English]");
        ep.Should().NotContain("[Dual-Audio]");

        var pack = NewznabIndexerService.BuildConsumetReleaseTitle(
            "So What's Wrong with Getting Reborn as a Goblin?",
            season: 1,
            episode: 0,
            isMovie: false,
            year: "2026",
            hasDub: false,
            isPack: true);

        pack.Should().Contain("[STRM]");
        pack.Should().Contain("[Japanese][Multi-Sub]");
        pack.Should().NotContain("[Dual-Audio]");
    }

    [Fact]
    public void BuildConsumetReleaseTitle_ShouldIncludeEnglishDualAudioOnlyWhenDubVerified()
    {
        var ep = NewznabIndexerService.BuildConsumetReleaseTitle(
            "Goblin Slayer",
            season: 1,
            episode: 1,
            isMovie: false,
            year: "2018",
            hasDub: true);

        ep.Should().Contain("[STRM]");
        ep.Should().Contain("[English][Dual-Audio][Multi-Sub]");
    }

    [Fact]
    public void HasVerifiedDub_ShouldHonorHasDubAndSubOrDubMetadata()
    {
        NewznabIndexerService.HasVerifiedDub(null).Should().BeFalse();
        NewznabIndexerService.HasVerifiedDub(new ConsumetAnimeInfo { HasDub = false }).Should().BeFalse();
        NewznabIndexerService.HasVerifiedDub(new ConsumetAnimeInfo { SubOrDub = "sub" }).Should().BeFalse();
        NewznabIndexerService.HasVerifiedDub(new ConsumetAnimeInfo { HasDub = true }).Should().BeTrue();
        NewznabIndexerService.HasVerifiedDub(new ConsumetAnimeInfo { SubOrDub = "both" }).Should().BeTrue();
        NewznabIndexerService.HasVerifiedDub(new ConsumetAnimeInfo { SubOrDub = "dub" }).Should().BeTrue();
    }

    [Fact]
    public void RankAndFilterConsumetResults_ShouldRejectUnrelatedShowsLikeBrave10()
    {
        var items = new List<NewznabIndexerService.ConsumetSearchItem>
        {
            new("brave-10", "Brave 10"),
            new("random-show", "Another World With Nothing Common")
        };

        var filtered = NewznabIndexerService.RankAndFilterConsumetResults(
            items,
            "So What's Wrong with Getting Reborn as a Goblin?",
            season: 1);

        filtered.Should().BeEmpty();
    }

    [Fact]
    public void RankAndFilterConsumetResults_ShouldReturnMatchingShowFirst()
    {
        var items = new List<NewznabIndexerService.ConsumetSearchItem>
        {
            new("brave-10", "Brave 10"),
            new("goblin-reborn", "So What's Wrong with Getting Reborn as a Goblin?")
        };

        var filtered = NewznabIndexerService.RankAndFilterConsumetResults(
            items,
            "So What's Wrong with Getting Reborn as a Goblin?",
            season: 1);

        filtered.Should().ContainSingle();
        filtered[0].Id.Should().Be("goblin-reborn");
    }

    [Fact]
    public void StreamAutoUpgradeService_ShouldClassifyUrlsCorrectly()
    {
        StreamAutoUpgradeService.IsConsumetStrmUrl("https://stream.example.com/AnimeKai/Stream/consumet/hianime/149986.mkv").Should().BeTrue();
        StreamAutoUpgradeService.IsConsumetStrmUrl("http://127.0.0.1:8096/AnimeKai/ConsumetHls/hianime/28096/master.m3u8").Should().BeTrue();
        StreamAutoUpgradeService.IsDirectStrmUrl("http://127.0.0.1:8096/StreamHub/DirectStream/anime?aniListId=116589&ep=1").Should().BeTrue();
        StreamAutoUpgradeService.IsConsumetStrmUrl("http://127.0.0.1:8096/StreamHub/DirectStream/anime?aniListId=116589&ep=1").Should().BeFalse();
    }
}
