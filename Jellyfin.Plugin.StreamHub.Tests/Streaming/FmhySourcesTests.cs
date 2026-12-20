using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public class FmhySourcesTests
{
    private sealed class StubFilm(string id, string url, string quality) : IFilmSource
    {
        public string Id => id;
        public string Name => id;
        public Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ResolvedVideo>>([new ResolvedVideo(new Uri(url), quality, new Dictionary<string, string>(), false, Hls: true)]);
    }

    private sealed class StubAnime(string id, string title, string url) : IAnimeSource
    {
        public string Id => id;
        public string Name => id;
        public Task<IReadOnlyList<SourceTitle>> SearchAsync(string t, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SourceTitle>>([new SourceTitle("s1", title)]);
        public Task<IReadOnlyList<SourceEpisode>> EpisodesAsync(string seriesId, Anime anime, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SourceEpisode>>([new SourceEpisode("ep1", 1, "Ep 1")]);
        public Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(string episodeId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ResolvedVideo>>([new ResolvedVideo(new Uri(url), "1080p", new Dictionary<string, string>(), false, Hls: true)]);
    }

    [Fact]
    public void VixSrc_ParsePlaylistUrl_AppendsTokenAndExpires()
    {
        const string html = """
            <script>
            window.masterPlaylist = {
                params: { 'token': 'abc123', 'expires': '1799999999' },
                url: 'https://vixsrc.to/playlist/27205'
            };
            </script>
            """;

        var uri = VixSrcSource.ParsePlaylistUrl(html);
        uri.Should().NotBeNull();
        uri!.AbsoluteUri.Should().Be("https://vixsrc.to/playlist/27205?token=abc123&expires=1799999999&h=1");
    }

    [Fact]
    public void VidSrc_And_VidLink_ParseExpectedUrls()
    {
        var iframe = VidSrcEmbedSource.ExtractIframeUri("<iframe src=\"//cloudnestra.com/rcp/abc\"></iframe>", new Uri("https://vidsrc-embed.ru/embed/movie?tmdb=27205"));
        iframe.Should().Be(new Uri("https://cloudnestra.com/rcp/abc"));

        var hls = VidSrcEmbedSource.ExtractHlsFromPlayer("file:\"https://cdn.example.com/master.m3u8\"");
        hls.Should().Be(new Uri("https://cdn.example.com/master.m3u8"));

        var (vlStream, vlSubs) = VidLinkSource.ParsePayload("""{"stream":{"playlist":"https://cdn.vidlink.pro/27205/master.m3u8"},"captions":[{"lang":"en","url":"https://subs.vidlink.pro/en.vtt"}]}""");
        vlStream.Should().Be(new Uri("https://cdn.vidlink.pro/27205/master.m3u8"));
        vlSubs.Should().ContainSingle(s => s.Language == "en");
    }

    [Fact]
    public void AniZone_And_AllAnime_ParseSearchAndDecodeUrls()
    {
        var azTitles = AniZoneSource.ParseSearchHtml("<a href=\"/anime/frieren-2023\">Frieren</a>");
        azTitles.Should().ContainSingle(t => t.Id == "frieren-2023" && t.Title == "Frieren");

        var aaTitles = AllAnimeSource.ParseSearchJson("""{"data":{"shows":{"edges":[{"_id":"id1","name":"Frieren"}]}}}""");
        aaTitles.Should().ContainSingle(t => t.Id == "id1" && t.Title == "Frieren");

        // Encode "https://x" with XOR 0x38
        var decoded = AllAnimeSource.DecodeAllAnimeUrl("--504c4c484b02171740");
        decoded.Should().Be("https://x");
    }

    [Fact]
    public void Deduplicator_StripsEphemeralTokens_AndRanksHighestQuality()
    {
        var a = new FilmVersion(new StubFilm("vidly", "https://cdn.example.com/v/master.m3u8?token=111", "720p"), [new ResolvedVideo(new Uri("https://cdn.example.com/v/master.m3u8?token=111"), "720p", new Dictionary<string, string>(), false, Hls: true)], 720, true, TimeSpan.FromSeconds(1));
        var b = new FilmVersion(new StubFilm("vixsrc", "https://cdn.example.com/v/master.m3u8?token=222", "1080p"), [new ResolvedVideo(new Uri("https://cdn.example.com/v/master.m3u8?token=222"), "1080p", new Dictionary<string, string>(), false, Hls: true)], 1080, false, TimeSpan.FromSeconds(2));

        var result = UnifiedStreamDeduplicator.DeduplicateAndRank([a, b], maxHeight: null, preferH264: false, deduplicate: true);
        result.Should().ContainSingle();
        result[0].Source.Id.Should().Be("vixsrc");
        result[0].Height.Should().Be(1080);
    }

    [Fact]
    public async Task SeerrDirectScan_SkipsDowngradeWhenLocalQualityIsHigher()
    {
        var health = new VideoHealth();
        using var http = new SafeHttp();
        var filmSources = new FilmSources([new StubFilm("vidly", "https://cdn.example.com/720.m3u8", "720p")], health, http);
        var registry = new SourceRegistry([new StubAnime("anizone", "Frieren", "https://cdn.example.com/ep1.m3u8")], health);
        var scanner = new SeerrDirectScanService(filmSources, registry, NullLogger<SeerrDirectScanService>.Instance);

        var cfg = new PluginConfiguration();
        cfg.Streaming.ProvidersMigrated = true;
        cfg.Streaming.SeerrEnabledProviders = ["vidly"];

        var film = new Film(27205, FilmKind.Movie, "Inception", 2010, "", null, 148, false);
        var res = await scanner.ScanFilmAsync(film, null, null, cfg, existingLocalHeight: 2160, ct: TestContext.Current.CancellationToken);
        res.Found.Should().BeFalse();
        res.SkippedAsDowngrade.Should().BeTrue();
    }
}
