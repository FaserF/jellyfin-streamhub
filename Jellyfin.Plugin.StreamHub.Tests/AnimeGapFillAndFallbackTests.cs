using System.Net;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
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

    [Fact]
    public void HasEnglishAudioInNfo_ShouldIgnoreSubtitleLanguageAndMatchAudioOnly()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-nfo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var jaOnly = Path.Combine(tmpDir, "ja.nfo");
            File.WriteAllText(jaOnly, "<episodedetails><audio><language>jpn</language></audio><subtitle><language>eng</language></subtitle></episodedetails>");
            AnimeGapFillService.HasEnglishAudioInNfo(jaOnly).Should().BeFalse();

            var dual = Path.Combine(tmpDir, "dual.nfo");
            File.WriteAllText(dual, "<episodedetails><audio><language>jpn</language></audio><audio><language>eng</language></audio></episodedetails>");
            AnimeGapFillService.HasEnglishAudioInNfo(dual).Should().BeTrue();

            var ger = Path.Combine(tmpDir, "de.nfo");
            File.WriteAllText(ger, "<episodedetails><audio><language>deu</language></audio></episodedetails>");
            AnimeGapFillService.HasEnglishAudioInNfo(ger).Should().BeTrue();

            AnimeGapFillService.HasEnglishAudioInNfo(Path.Combine(tmpDir, "missing.nfo")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("Episode 10", "Blue Box - S02E10 [AnimeKai-Fill]")]
    [InlineData(null, "Blue Box - S02E10 [AnimeKai-Fill]")]
    [InlineData("   ", "Blue Box - S02E10 [AnimeKai-Fill]")]
    [InlineData("Real Title", "Blue Box - S02E10 - Real Title [AnimeKai-Fill]")]
    public void BuildEpisodeFileStem_ShouldOmitGenericEpisodeTitle(string? rawTitle, string expected)
    {
        AnimeGapFillService.BuildEpisodeFileStem("Blue Box", 2, 10, rawTitle, AnimeGapFillService.FillTag)
            .Should().Be(expected);
    }

    [Fact]
    public async Task ResolveAltAudioAsync_ShouldUseAuthHelperAndReturnAltUrlWhenDubPresent()
    {
        Uri? capturedUri = null;
        string? capturedKey = null;
        var handler = new StubHandler(req =>
        {
            capturedUri = req.RequestUri;
            if (req.Headers.TryGetValues(ConsumetProxyAuthHelper.HeaderName, out var vals))
            {
                capturedKey = string.Join(",", vals);
            }

            const string payload = """{"sources":[{"url":"https://cdn.example/dub.m3u8","isM3U8":true}],"dubUrl":"https://cdn.example/dub.m3u8","subtitles":[]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        using (var authResp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(http, "http://consumet-proxy:3000/anime/hianime/watch/123?category=dub", cancellationToken: TestContext.Current.CancellationToken, apiKey: "secret-key"))
        {
            authResp.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        capturedKey.Should().Be("secret-key");

        var (altUrl, _) = await MkvDualAudioHelper.ResolveAltAudioAsync(
            http,
            "http://consumet-proxy:3000",
            "hianime",
            "ep-42",
            "sub",
            TestContext.Current.CancellationToken);

        capturedUri?.AbsoluteUri.Should().Be("http://consumet-proxy:3000/anime/hianime/watch/ep-42?category=dub");
        altUrl.Should().Be("https://cdn.example/dub.m3u8");
    }

    [Fact]
    public async Task FetchWatchMetadataAsync_ShouldPreserveDubUrlWhenMergingPrimaryAndAlternate()
    {
        var handler = new StubHandler(req =>
        {
            var isDub = req.RequestUri?.Query.Contains("category=dub", StringComparison.OrdinalIgnoreCase) == true;
            var payload = isDub
                ? """{"sources":[{"url":"https://cdn.example/dub.m3u8","isM3U8":true}],"intro":{"start":10,"end":95},"outro":{"start":1300,"end":1390},"durationSeconds":1420}"""
                : """{"sources":[{"url":"https://cdn.example/sub.m3u8","isM3U8":true}],"dubUrl":"https://cdn.example/dub.m3u8","subtitles":[]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var watch = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(
            http,
            "http://consumet-proxy:3000/anime/hianime/stream/merge-test-999/master.m3u8",
            "http://consumet-proxy:3000",
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        watch.Should().NotBeNull();
        watch!.DubUrl.Should().Be("https://cdn.example/dub.m3u8");
        watch.Intro.Should().NotBeNull();
        watch.Outro.Should().NotBeNull();
        watch.DurationSeconds.Should().Be(1420);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
