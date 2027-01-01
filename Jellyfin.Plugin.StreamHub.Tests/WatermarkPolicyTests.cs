using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class WatermarkPolicyTests
{
    private sealed class FakeAnimeSource(
        string id,
        string name,
        Func<string, IReadOnlyList<ResolvedVideo>> resolve,
        Func<string, IReadOnlyList<ResolvedVideo>>? resolveDub = null) : IAnimeSource
    {
        public string Id => id;
        public string Name => name;
        public Task<IReadOnlyList<SourceTitle>> SearchAsync(string title, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SourceTitle>>([new("show-1", title, 2024)]);

        public Task<IReadOnlyList<SourceEpisode>> EpisodesAsync(string seriesId, Anime anime, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SourceEpisode>>([new("ep-1", 1, "Episode 1")]);

        public Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(string episodeId, CancellationToken ct) =>
            Task.FromResult(resolve(episodeId));

        public Task<IReadOnlyList<ResolvedVideo>> ResolveDubAsync(string episodeId, CancellationToken ct) =>
            Task.FromResult(resolveDub is null ? [] : resolveDub(episodeId));
    }

    [Fact]
    public void DefaultConfig_ShouldFlagHiAnimeAndZokoAndLeaveOthersClean()
    {
        var cfg = new PluginConfiguration();

        cfg.DeprioritizeWatermarkedSources.Should().BeTrue();
        WatermarkPolicyHelper.IsWatermarkedProvider("zoko", cfg).Should().BeTrue();
        WatermarkPolicyHelper.IsWatermarkedProvider("hianime", cfg).Should().BeTrue();
        WatermarkPolicyHelper.WatermarkRank("zoko", cfg).Should().Be(1);

        WatermarkPolicyHelper.IsWatermarkedProvider("animegg", cfg).Should().BeFalse();
        WatermarkPolicyHelper.IsWatermarkedProvider("animeheaven", cfg).Should().BeFalse();
        WatermarkPolicyHelper.IsWatermarkedProvider("anizone", cfg).Should().BeFalse();
        WatermarkPolicyHelper.IsWatermarkedProvider("allanime", cfg).Should().BeFalse();
        WatermarkPolicyHelper.WatermarkRank("animegg", cfg).Should().Be(0);
    }

    [Fact]
    public void OptOut_ShouldTreatAllProvidersAndHostsAsClean()
    {
        var cfg = new PluginConfiguration { DeprioritizeWatermarkedSources = false };

        WatermarkPolicyHelper.IsWatermarkedProvider("zoko", cfg).Should().BeFalse();
        WatermarkPolicyHelper.IsWatermarkedHost(new Uri("https://cdn.hianime.at/video.m3u8"), cfg).Should().BeFalse();
        WatermarkPolicyHelper.WatermarkRank("zoko", new Uri("https://hianime.at/stream.m3u8"), cfg).Should().Be(0);
    }

    [Fact]
    public void IsWatermarkedHost_ShouldMatchExactAndSubdomainsWithoutFalsePositives()
    {
        var cfg = new PluginConfiguration { WatermarkedProvidersOrHosts = "zoko,hianime.at,hianime.fm" };

        WatermarkPolicyHelper.IsWatermarkedHost(new Uri("https://hianime.at/master.m3u8"), cfg).Should().BeTrue();
        WatermarkPolicyHelper.IsWatermarkedHost(new Uri("https://cdn.hianime.at/seg.ts"), cfg).Should().BeTrue();
        WatermarkPolicyHelper.IsWatermarkedHost(new Uri("https://edge.hianime.fm/master.m3u8"), cfg).Should().BeTrue();

        WatermarkPolicyHelper.IsWatermarkedHost(new Uri("https://not-hianime.at/master.m3u8"), cfg).Should().BeFalse();
        WatermarkPolicyHelper.IsWatermarkedHost(new Uri("https://myzoko.com/master.m3u8"), cfg).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveWithFallbackAsync_ShouldPreferCleanSourceOverWatermarkedPreferred()
    {
        var streamingCfg = new StreamingConfiguration
        {
            EnableStreamingChannels = true,
            EnableHiAnime = true,
            EnableAnimeGg = true,
            AnimeProviderFallback = true
        };
        var policyCfg = new PluginConfiguration
        {
            DeprioritizeWatermarkedSources = true,
            WatermarkedProvidersOrHosts = "zoko,hianime.at"
        };

        var zoko = new FakeAnimeSource("zoko", "HiAnime", _ =>
            [new ResolvedVideo(new Uri("https://cdn.hianime.at/ep1.m3u8"), "1080p", new Dictionary<string, string>(), false, Hls: true)]);
        var animeGg = new FakeAnimeSource("animegg", "AnimeGG", _ =>
            [new ResolvedVideo(new Uri("https://clean.example.com/ep1.mp4"), "1080p", new Dictionary<string, string>(), false, Hls: false)]);

        using var registry = new SourceRegistry([zoko, animeGg]);
        var anime = new Anime(100, "Test Show", [], 2024, "Overview", null, 24, false, [], MalId: 200, AvailableEpisodes: 12);

        var playback = await registry.ResolveWithFallbackAsync(
            anime,
            1,
            SourceRegistry.Key("zoko", "ep-1"),
            CancellationToken.None,
            settings: streamingCfg,
            listedExact: true,
            watermarkConfig: policyCfg);

        SourceRegistry.Split(playback.Key).Provider.Should().Be("animegg");
        playback.Videos[0].Url.Host.Should().Be("clean.example.com");
    }

    [Fact]
    public async Task ResolveWithFallbackAsync_ShouldFallbackToWatermarkedWhenCleanFails()
    {
        var streamingCfg = new StreamingConfiguration
        {
            EnableStreamingChannels = true,
            EnableHiAnime = true,
            EnableAnimeGg = true,
            AnimeProviderFallback = true
        };
        var policyCfg = new PluginConfiguration
        {
            DeprioritizeWatermarkedSources = true,
            WatermarkedProvidersOrHosts = "zoko,hianime.at"
        };

        var zoko = new FakeAnimeSource("zoko", "HiAnime", _ =>
            [new ResolvedVideo(new Uri("https://cdn.hianime.at/ep1.m3u8"), "1080p", new Dictionary<string, string>(), false, Hls: true)]);
        var animeGg = new FakeAnimeSource("animegg", "AnimeGG", _ => throw new ProviderException("Down"));

        using var registry = new SourceRegistry([zoko, animeGg]);
        var anime = new Anime(101, "Only On HiAnime", [], 2024, "Overview", null, 24, false, [], MalId: 201, AvailableEpisodes: 12);

        var playback = await registry.ResolveWithFallbackAsync(
            anime,
            1,
            SourceRegistry.Key("zoko", "ep-1"),
            CancellationToken.None,
            settings: streamingCfg,
            listedExact: true,
            watermarkConfig: policyCfg);

        SourceRegistry.Split(playback.Key).Provider.Should().Be("zoko");
        playback.Videos[0].Url.Host.Should().Be("cdn.hianime.at");
    }

    [Fact]
    public async Task TryResolveDubAsync_ShouldFallThroughWhenPrimaryDubUrlIsUnreachable()
    {
        var streamingCfg = new StreamingConfiguration
        {
            EnableStreamingChannels = true,
            EnableHiAnime = true,
            EnableAnimeGg = true
        };
        var policyCfg = new PluginConfiguration { DeprioritizeWatermarkedSources = false };

        var zoko = new FakeAnimeSource(
            "zoko",
            "HiAnime",
            _ => [],
            _ => [new ResolvedVideo(new Uri("https://hls.dramahot.top/dead.m3u8"), "1080p", new Dictionary<string, string>(), false, Hls: true)]);
        var animeGg = new FakeAnimeSource(
            "animegg",
            "AnimeGG",
            _ => [],
            _ => [new ResolvedVideo(new Uri("https://cdn.animegg.example/dub.mp4"), "1080p", new Dictionary<string, string>(), false, Hls: false)]);

        using var registry = new SourceRegistry([zoko, animeGg])
        {
            DubReachabilityProbe = (video, _) => Task.FromResult(video.Url.Host != "hls.dramahot.top")
        };
        var anime = new Anime(102, "Dub Fallback Show", [], 2024, "Overview", null, 24, false, [], MalId: 202, AvailableEpisodes: 12);

        var playback = await registry.TryResolveDubAsync(
            anime,
            1,
            SourceRegistry.Key("zoko", "ep-1"),
            CancellationToken.None,
            settings: streamingCfg,
            watermarkConfig: policyCfg);

        playback.Should().NotBeNull();
        SourceRegistry.Split(playback!.Key).Provider.Should().Be("animegg");
        playback.Videos[0].Url.Host.Should().Be("cdn.animegg.example");
    }

    [Fact]
    public async Task TryResolveDubAsync_ShouldReturnNullWhenAllDubCandidatesAreUnreachable()
    {
        var streamingCfg = new StreamingConfiguration
        {
            EnableStreamingChannels = true,
            EnableHiAnime = true,
            EnableAnimeGg = true
        };
        var policyCfg = new PluginConfiguration { DeprioritizeWatermarkedSources = false };

        var zoko = new FakeAnimeSource(
            "zoko",
            "HiAnime",
            _ => [],
            _ => [new ResolvedVideo(new Uri("https://hls.dramahot.top/dead.m3u8"), "1080p", new Dictionary<string, string>(), false, Hls: true)]);
        var animeGg = new FakeAnimeSource(
            "animegg",
            "AnimeGG",
            _ => [],
            _ => [new ResolvedVideo(new Uri("https://dead.animegg.example/dub.mp4"), "1080p", new Dictionary<string, string>(), false, Hls: false)]);

        using var registry = new SourceRegistry([zoko, animeGg])
        {
            DubReachabilityProbe = (_, _) => Task.FromResult(false)
        };
        var anime = new Anime(103, "All Dead Dubs", [], 2024, "Overview", null, 24, false, [], MalId: 203, AvailableEpisodes: 12);

        var playback = await registry.TryResolveDubAsync(
            anime,
            1,
            SourceRegistry.Key("zoko", "ep-1"),
            CancellationToken.None,
            settings: streamingCfg,
            watermarkConfig: policyCfg);

        playback.Should().BeNull();
    }

    [Fact]
    public async Task TryResolveDubAsync_ShouldSkipDeadFirstVideoAndKeepReachableBackup()
    {
        var streamingCfg = new StreamingConfiguration
        {
            EnableStreamingChannels = true,
            EnableHiAnime = true
        };
        var policyCfg = new PluginConfiguration { DeprioritizeWatermarkedSources = false };

        var zoko = new FakeAnimeSource(
            "zoko",
            "HiAnime",
            _ => [],
            _ =>
            [
                new ResolvedVideo(new Uri("https://hls.dramahot.top/dead-1080.m3u8"), "1080p", new Dictionary<string, string>(), false, Hls: true),
                new ResolvedVideo(new Uri("https://live.cdn.example/live-720.m3u8"), "720p", new Dictionary<string, string>(), false, Hls: true)
            ]);

        using var registry = new SourceRegistry([zoko])
        {
            DubReachabilityProbe = (video, _) => Task.FromResult(video.Url.Host == "live.cdn.example")
        };
        var anime = new Anime(104, "Multi Quality Dub", [], 2024, "Overview", null, 24, false, [], MalId: 204, AvailableEpisodes: 12);

        var playback = await registry.TryResolveDubAsync(
            anime,
            1,
            SourceRegistry.Key("zoko", "ep-1"),
            CancellationToken.None,
            settings: streamingCfg,
            watermarkConfig: policyCfg);

        playback.Should().NotBeNull();
        playback!.Videos.Should().HaveCount(1);
        playback.Videos[0].Url.Host.Should().Be("live.cdn.example");
    }
}
