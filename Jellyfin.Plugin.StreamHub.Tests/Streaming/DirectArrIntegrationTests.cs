using System.Xml.Linq;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public class DirectArrIntegrationTests
{
    [Fact]
    public void DirectArrHelper_BuildSignedUrls_VerifyCorrectlyWithHmac()
    {
        var config = new PluginConfiguration
        {
            PublicServerUrl = "https://jf.example.com",
            StreamSigningSecret = Environment.GetEnvironmentVariable("TEST_SIGNING_SECRET") ?? Guid.NewGuid().ToString("N")
        };

        var animeUrl = DirectArrHelper.BuildSignedDirectAnimeUrl(config, 154587, 3);
        animeUrl.Should().StartWith("https://jf.example.com/StreamHub/DirectStream/anime?aniListId=154587&ep=3");
        var animeUri = new Uri(animeUrl);
        var animeQuery = System.Web.HttpUtility.ParseQueryString(animeUri.Query);
        MovieTvController.VerifySignature(
            config,
            "direct-anime",
            animeQuery["ep"]!,
            animeQuery["aniListId"]!,
            long.Parse(animeQuery["exp"]!),
            animeQuery["sig"]!).Should().BeTrue();
        MovieTvController.VerifySignature(
            config,
            "direct-anime",
            "4",
            animeQuery["aniListId"]!,
            long.Parse(animeQuery["exp"]!),
            animeQuery["sig"]!).Should().BeFalse();

        var filmUrl = DirectArrHelper.BuildSignedDirectFilmUrl(config, 27205, isMovie: true, season: 1, episodeNumber: 1);
        filmUrl.Should().StartWith("https://jf.example.com/StreamHub/DirectStream/film?tmdbId=27205&kind=movie");
        var filmUri = new Uri(filmUrl);
        var filmQuery = System.Web.HttpUtility.ParseQueryString(filmUri.Query);
        MovieTvController.VerifySignature(
            config,
            "direct-film",
            "movie",
            filmQuery["tmdbId"]!,
            long.Parse(filmQuery["exp"]!),
            filmQuery["sig"]!).Should().BeTrue();
    }

    [Fact]
    public void NewznabIndexerService_SyntheticNzb_RoundTripsDirectAnimeAndFilmTokens()
    {
        var indexer = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);

        var animeToken = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
            "direct-anime", "anilist", "154587", "Sousou no Frieren", "1", 1, 1, null, null, null, false));
        var nzb = indexer.BuildSyntheticNzb(animeToken);
        var doc = XDocument.Parse(nzb);
        var metaToken = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta" && (string?)e.Attribute("type") == "animekai-token")?.Value;
        metaToken.Should().Be(animeToken);

        var decoded = NewznabIndexerService.DecodeToken(metaToken);
        decoded.Should().NotBeNull();
        decoded!.Source.Should().Be("direct-anime");
        decoded.ShowSlug.Should().Be("154587");
        decoded.ShowTitle.Should().Be("Sousou no Frieren");
    }

    [Fact]
    public async Task NewznabIndexerService_BlankQuery_ReturnsEmptyRssFeed()
    {
        var indexer = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);
        var config = new PluginConfiguration { EnableArrIndexer = true };

        var xml = await indexer.SearchAsync("search", null, null, null, null, null, null, "http://127.0.0.1:8096", "key123", config, CancellationToken.None);
        var doc = XDocument.Parse(xml);
        doc.Descendants("item").Should().BeEmpty();
    }

    [Fact]
    public void DirectStrmMigrationService_ParsesConsumetUrlsAndEpisodeNumbers()
    {
        DirectStrmMigrationService.IsConsumetStrmUrl("https://jellyfin.example.com/AnimeKai/Stream/consumet/hianime/123.mkv").Should().BeTrue();
        DirectStrmMigrationService.IsConsumetStrmUrl("https://pixeldrain.net/api/file/abc").Should().BeFalse();
        DirectStrmMigrationService.IsConsumetStrmUrl("http://127.0.0.1:8096/api/youtubePlugin/stream/xyz").Should().BeFalse();

        DirectStrmMigrationService.ExtractEpisodeNumber("Frieren - S01E05 - A Phantom").Should().Be(5m);
        DirectStrmMigrationService.ExtractEpisodeNumber("Show - S01E12.5 - Recap").Should().Be(12.5m);
        DirectStrmMigrationService.StripYear("Made in Abyss Dawn of the Deep Soul (2020)").Should().Be("Made in Abyss Dawn of the Deep Soul");
    }

    [Theory]
    [InlineData("Komi Can't Communicate", "Komi Can't Communicate", true)]
    [InlineData("Komi Can't Communicate", "Komi-san wa, Komyushou desu.", false)]
    [InlineData("Komi Can't Communicate", "Digimon: Digital Monsters 02", false)]
    [InlineData("Komi Can't Communicate", "Komi Can't Communicate Season 2", true)]
    [InlineData("Frieren: Beyond Journey's End", "Frieren: Beyond Journey's End", true)]
    [InlineData("Frieren", "Frieren: Beyond Journey's End", true)]
    [InlineData("Solo Leveling", "One Piece", false)]
    [InlineData("Tokyo Revengers", "Tokyo Revengers", true)]
    [InlineData("Restaurant to Another World", "Restaurant to Another World", true)]
    [InlineData("Failure Frame", "Failure Frame: I Became the Strongest and Annihilated Everything with Low-Level Spells", true)]
    [InlineData("Secrets of the Silent Witch", "Secrets of the Silent Witch", true)]
    [InlineData("02", "Super Dimension Century Orguss 02", false)]
    [InlineData("02", "Digimon Adventure 02", false)]
    [InlineData("1", "Show 1", false)]
    public void DirectArrHelper_IsTitleMatch_PreventsFalseMatches(string query, string candidate, bool expected)
    {
        DirectArrHelper.IsTitleMatch(query, candidate).Should().Be(expected);
    }

    [Fact]
    public void DirectArrHelper_BuildDirectAnimeReleaseTitle_TagsDubOnlyWhenVerified()
    {
        var subEp = DirectArrHelper.BuildDirectAnimeReleaseTitle("Failure Frame", 1, 2, hasDub: false);
        subEp.Should().Contain("[STRM][Japanese][Multi-Sub]");
        subEp.Should().NotContain("[Dual-Audio]");
        subEp.Should().NotContain("[English]");

        var dubEp = DirectArrHelper.BuildDirectAnimeReleaseTitle("Failure Frame", 1, 2, hasDub: true);
        dubEp.Should().Contain("[STRM][English][Dual-Audio][Multi-Sub]");

        var subPack = DirectArrHelper.BuildDirectAnimeReleaseTitle("Failure Frame", 1, 0, hasDub: false, isPack: true);
        subPack.Should().Contain("- S01 [1080p][WEB-DL][STRM][Japanese][Multi-Sub]");
        subPack.Should().NotContain("[Dual-Audio]");

        var stripped = DirectArrHelper.BuildDirectAnimeReleaseTitle("Natsume's Book of Friends Season 5", 5, 8, hasDub: true);
        stripped.Should().Be("[AnimeKai][StreamHub-Direct] Natsume's Book of Friends - S05E08 [1080p][WEB-DL][STRM][English][Dual-Audio][Multi-Sub]");
    }

    [Fact]
    public void DirectArrHelper_DiscoverFranchiseSeasons_FindsMultipleRegularSeasonsAndSkipsSpecials()
    {
        var items = new[]
        {
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(101, "Record of Ragnarok", [], 2021, "", null, null, false, [], AvailableEpisodes: 12),
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(102, "Record of Ragnarok Season 2", [], 2023, "", null, null, false, [], AvailableEpisodes: 15),
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(103, "Record of Ragnarok 3rd Season", [], 2025, "", null, null, false, [], AvailableEpisodes: 12),
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(104, "Record of Ragnarok OVA", [], 2022, "", null, null, false, [], AvailableEpisodes: 1),
        };

        var seasons = DirectArrHelper.DiscoverFranchiseSeasons(items, "Record of Ragnarok", items[0]);
        seasons.Select(s => (s.Season, s.Item.Id)).Should().Equal((1, 101), (2, 102), (3, 103));
    }

    [Fact]
    public void ArrStagingHelper_StageConsumetStrmFromDirectory_NormalizesSeason2RelativeFile()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"streamhub-stage-{Guid.NewGuid():N}");
        var showDir = Path.Combine(tempRoot, "Chained Soldier Season 2 [Uncensored]");
        var stagingBase = Path.Combine(tempRoot, "staging");
        Directory.CreateDirectory(showDir);
        File.WriteAllText(Path.Combine(showDir, "Chained Soldier - S01E03.strm"), "https://example.com/e3.m3u8");
        try
        {
            var cfg = new PluginConfiguration { ArrDownloadPath = stagingBase };
            var payload = new NzbPayloadToken("consumet", "hianime", "chained-2", "Chained Soldier Season 2", "3", 2, 3, null, null, null, false);
            var jobDir = ArrStagingHelper.StageConsumetStrmFromDirectory(cfg, "nzo-test", showDir, payload);
            jobDir.Should().NotBeEmpty();
            Directory.GetFiles(jobDir).Select(Path.GetFileName).Should().ContainSingle().Which.Should().Contain("S02E03");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
