using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public sealed class DirectStreamHealthTests
{
    private sealed class FailingSearchSource(string id, Exception failure) : IAnimeSource
    {
        public string Id => id;
        public string Name => id;
        public int SearchCalls { get; private set; }

        public Task<IReadOnlyList<SourceTitle>> SearchAsync(string title, CancellationToken ct)
        {
            SearchCalls++;
            return Task.FromException<IReadOnlyList<SourceTitle>>(failure);
        }

        public Task<IReadOnlyList<SourceEpisode>> EpisodesAsync(string seriesId, Anime anime, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SourceEpisode>>([]);

        public Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(string episodeId, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<ResolvedVideo>>([]);
    }

    [Fact]
    public async Task MatchAsync_RecordsHealthFailure_AndSearchAsyncSkipsTrippedSource()
    {
        var health = new VideoHealth();
        var source = new FailingSearchSource("animegg", new HttpRequestException("timeout"));
        var anime = new Anime(1, "Test Show", [], 2026, "Summary", null, 24, false, []);

        for (var i = 0; i < 3; i++)
        {
            var result = await SourceRegistry.MatchAsync(source, anime, CancellationToken.None, health);
            result.Error.Should().NotBeNullOrEmpty();
            result.Titles.Should().BeEmpty();
        }

        health.Usable("animegg").Should().BeFalse();
        source.SearchCalls.Should().Be(3);

        using var registry = new SourceRegistry([source], health);
        var matches = await registry.SearchAsync(anime, CancellationToken.None, new HashSet<string> { "animegg" });
        matches.Should().ContainSingle();
        matches[0].Titles.Should().BeEmpty();
        source.SearchCalls.Should().Be(3);
    }

    [Fact]
    public void OrderNonDecoyFirst_DeprioritizesRecordedDecoyHost_WithoutDroppingIt()
    {
        DirectStreamController.ClearDecoyHosts();
        try
        {
            var decoyA = new ResolvedVideo(new Uri("https://ct.animeheaven.me/video.mp4?a=1"), "source", new Dictionary<string, string>(), true);
            var decoyB = new ResolvedVideo(new Uri("https://ct.animeheaven.me/video.mp4?a=2"), "source", new Dictionary<string, string>(), true);
            var real = new ResolvedVideo(new Uri("https://ab.animeheaven.me/video.mp4?a=3"), "source", new Dictionary<string, string>(), true);

            DirectStreamController.IsKnownDecoyHost("animeheaven", "ct.animeheaven.me").Should().BeFalse();
            DirectStreamController.RecordDecoyHost("animeheaven", "ct.animeheaven.me");
            DirectStreamController.IsKnownDecoyHost("animeheaven", "ct.animeheaven.me").Should().BeTrue();
            DirectStreamController.IsKnownDecoyHost("animeheaven", "ab.animeheaven.me").Should().BeFalse();

            var ordered = DirectStreamController.OrderNonDecoyFirst([decoyA, decoyB, real], "animeheaven");
            ordered.Should().HaveCount(3);
            ordered[0].Url.Host.Should().Be("ab.animeheaven.me");
            ordered[1].Url.Host.Should().Be("ct.animeheaven.me");
            ordered[2].Url.Host.Should().Be("ct.animeheaven.me");
        }
        finally
        {
            DirectStreamController.ClearDecoyHosts();
        }
    }
}
