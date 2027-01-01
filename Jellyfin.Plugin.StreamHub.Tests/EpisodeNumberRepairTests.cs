using System.IO;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class EpisodeNumberRepairTests
{
    [Theory]
    [InlineData("/data/tv/Reincarnated as a Sword (2022)/Season 02/Reincarnated.as.a.Sword.S02E10.The.Princess.Inspires.Her.People.1080p.HIDIVE.WEB-DL.mkv", true, 2, 10)]
    [InlineData("/data/tv/Black Clover/Season 01/Black.Clover.S01E12.1080p.Blu-Ray.x265.mkv", true, 1, 12)]
    [InlineData("/data/tv/Show/Season 02/Show - S02E04 - Title.strm", true, 2, 4)]
    [InlineData("/data/tv/Show/Specials/Show - S00E01 - OVA.mkv", true, 0, 1)]
    [InlineData("/data/tv/Shangri-La Frontier/Season 01/Shangri-La Frontier (2023) S01E02 (1080p BluRay x265 SDR OPUS 5.1 DUAL - DarQ HONE).mkv", true, 1, 2)]
    [InlineData("/data/tv/Solo Leveling (2024)/Season 00/S00E05 - Beyond the System [EmbyEpisode-a47c44ad2c045774a8981f3b8a515fbf].strm", true, 0, 5)]
    [InlineData("/data/tv/Show/Season 01/RandomNameWithoutEpisodeTag.mkv", false, 0, 0)]
    public void TryParseSeasonEpisode_ShouldParseStandardAndSceneNames(string path, bool expectedOk, int expectedSeason, int expectedEp)
    {
        var ok = EpisodeNumberRepairHelper.TryParseSeasonEpisode(path, out var season, out var ep);
        ok.Should().Be(expectedOk);
        if (expectedOk)
        {
            season.Should().Be(expectedSeason);
            ep.Should().Be(expectedEp);
        }
    }

    [Theory]
    [InlineData("/data/tv/Solo Leveling (2024)/Season 00/S00E05 - Beyond the System [EmbyEpisode-abc].strm", false)]
    [InlineData("/data/emby/profiles/user1/Show/S01E01.strm", true)]
    [InlineData("/data/youtube/channel/video.strm", true)]
    [InlineData("/data/tv/mediathek/Show/S01E01.strm", true)]
    public void IsExternalVirtualLibraryRoot_ShouldAllowEmbyEpisodesInsideTvRoot(string path, bool expected)
    {
        EpisodeNumberRepairHelper.IsExternalVirtualLibraryRoot(path).Should().Be(expected);
    }

    [Theory]
    [InlineData("S00E01 - How to Get Stronger", "How to Get Stronger")]
    [InlineData("S02E13: On to the Next Target", "On to the Next Target")]
    [InlineData("Arise", "Arise")]
    public void StripEpisodeCodePrefix_ShouldStripLeadingSeasonEpisodeCode(string input, string expected)
    {
        AnimeNfoBuilder.StripEpisodeCodePrefix(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("Shangri-La.Frontier.S01E01.What.Do.You.Play.Games.For", true)]
    [InlineData("KonoSuba.Gods.Blessing.On.This.Wonderful.World.S01E05.v2.1080p.BluRay.Dual-Audio.Opus.2.0.x265-YURASUKA", true)]
    [InlineData("[LostYears] Show Title - S02E09 (BDRip 1080p x265 FLAC)", true)]
    [InlineData("Show - S03E08 (BD Remux 1080p) [Dual Audio] [PMR]", true)]
    [InlineData("Student council staff members - S01E01 - Episode 1 [WEBDL-1080p][STRM]", true)]
    [InlineData("What Do You Play Games For?", false)]
    [InlineData("A Price for This Cursed Sword!", false)]
    [InlineData("Shangri-La Frontier", false)]
    public void IsSceneFilenameTitle_ShouldDetectDotSeparatedSceneTitles(string input, bool expected)
    {
        AnimeNfoBuilder.IsSceneFilenameTitle(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("KonoSuba.Gods.Blessing.On.This.Wonderful.World.S01E05.v2.1080p.BluRay.Dual-Audio.Opus.2.0.x265-YURASUKA")]
    [InlineData("KonoSuba – Gods blessing on this wonderful world!!")]
    public void CleanEpisodeNfo_ShouldStripPoisonedTitleAndEnsureUnlocked(string poisonedTitle)
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-epnfo-poison-{Path.GetRandomFileName()}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var nfoPath = Path.Combine(tmpDir, "S01E05.nfo");
            File.WriteAllText(nfoPath, $"""
                <?xml version="1.0" encoding="utf-8" standalone="yes"?>
                <episodedetails>
                  <title>{poisonedTitle}</title>
                  <originaltitle>{poisonedTitle}</originaltitle>
                  <season>1</season>
                  <episode>5</episode>
                </episodedetails>
                """);

            EpisodeNumberRepairHelper.CleanEpisodeNfo(
                nfoPath,
                1,
                5,
                missingNumbers: false,
                seriesImdbId: null,
                out _,
                out var strippedPrefix,
                out var modified,
                showTitle: "KonoSuba – Gods blessing on this wonderful world!!");

            modified.Should().BeTrue();
            strippedPrefix.Should().BeTrue();
            var content = File.ReadAllText(nfoPath);
            content.Should().NotContain("<title>");
            content.Should().NotContain("<originaltitle>");
            content.Should().Contain("<lockdata>false</lockdata>");
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void CleanEpisodeNfo_ShouldUnlockStripPrefixAndRemovePoisonedSeriesImdbId()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-epnfo-{Path.GetRandomFileName()}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var nfoPath = Path.Combine(tmpDir, "S00E01.nfo");
            File.WriteAllText(nfoPath, """
                <?xml version="1.0" encoding="utf-8" standalone="yes"?>
                <episodedetails>
                  <lockdata>true</lockdata>
                  <title>S00E01 - How to Get Stronger</title>
                  <originaltitle>S00E01 - How to Get Stronger</originaltitle>
                  <imdbid>tt21209876</imdbid>
                  <uniqueid type="imdb">tt21209876</uniqueid>
                  <uniqueid type="tmdb">5153225</uniqueid>
                </episodedetails>
                """);

            EpisodeNumberRepairHelper.CleanEpisodeNfo(
                nfoPath,
                0,
                1,
                missingNumbers: true,
                seriesImdbId: "tt21209876",
                out var removedImdb,
                out var strippedPrefix,
                out var modified);

            modified.Should().BeTrue();
            removedImdb.Should().BeTrue();
            strippedPrefix.Should().BeTrue();

            var content = File.ReadAllText(nfoPath);
            content.Should().Contain("<lockdata>false</lockdata>");
            content.Should().Contain("<season>0</season>");
            content.Should().Contain("<episode>1</episode>");
            content.Should().Contain("<title>How to Get Stronger</title>");
            content.Should().NotContain("tt21209876");
            content.Should().Contain("<uniqueid type=\"tmdb\">5153225</uniqueid>");
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }
}
