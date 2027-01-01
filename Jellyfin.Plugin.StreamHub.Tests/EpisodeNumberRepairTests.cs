using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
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

    [Theory]
    [InlineData("I Shall Survive Using Potions! - S01E05", "I Shall Survive Using Potions!", true)]
    [InlineData("Bottom-Tier Character Tomozaki - S01E01", "Bottom-Tier Character Tomozaki", true)]
    [InlineData("Perks of Reincarnation, Please!", "I Shall Survive Using Potions!", false)]
    public void IsGenericOrBrokenEpisodeTitle_ShouldDetectBareTrailingEpisodeCode(string title, string showTitle, bool expected)
    {
        AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(title, showTitle).Should().Be(expected);
    }

    [Fact]
    public void TryResolveParentSeriesAndSeason_And_ApplyParentLinkageRepair_ShouldRestoreOrphanedIdsAndNames()
    {
        var seriesId = Guid.NewGuid();
        var seasonId = Guid.NewGuid();
        var series = new Series { Id = seriesId, Name = "Harem in the Labyrinth of Another World" };
        var season = new Season { Id = seasonId, Name = "Season 01", ParentId = seriesId, SeriesId = seriesId };
        var ep = new Episode
        {
            Id = Guid.NewGuid(),
            ParentId = seasonId,
            SeriesId = Guid.Empty,
            SeasonId = Guid.Empty,
            SeriesName = string.Empty,
            SeasonName = string.Empty
        };

        var library = new Mock<ILibraryManager>();
        library.Setup(l => l.GetItemById(seasonId)).Returns(season);
        library.Setup(l => l.GetItemById(seriesId)).Returns(series);

        var resolved = EpisodeNumberRepairHelper.TryResolveParentSeriesAndSeason(ep, library.Object, out var outSeries, out var outSeason);
        resolved.Should().BeTrue();
        outSeries.Should().BeSameAs(series);
        outSeason.Should().BeSameAs(season);

        var changed = EpisodeNumberRepairHelper.ApplyParentLinkageRepair(ep, outSeries, outSeason);
        changed.Should().BeTrue();
        ep.SeriesId.Should().Be(seriesId);
        ep.SeasonId.Should().Be(seasonId);
        ep.SeriesName.Should().Be(series.Name);
        ep.SeasonName.Should().Be(season.Name);
    }

    [Fact]
    public async Task RepairMissingEpisodeNumbersInDbAsync_ShouldRepairOrphanedLinksAndNumbersAndTriggerUrgentRefresh()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-eplink-{Path.GetRandomFileName()}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var strmPath = Path.Combine(tmpDir, "Harem - S01E01.strm");
            File.WriteAllText(strmPath, "http://127.0.0.1:8096/StreamHub/DirectStream/anime/127090/1");

            var seriesId = Guid.NewGuid();
            var seasonId = Guid.NewGuid();
            var series = new Series { Id = seriesId, Name = "Harem in the Labyrinth of Another World" };
            var season = new Season { Id = seasonId, Name = "Season 01", ParentId = seriesId, SeriesId = seriesId };
            var ep = new Episode
            {
                Id = Guid.NewGuid(),
                Name = "Harem - S01E01",
                Path = strmPath,
                ParentId = seasonId,
                SeriesId = Guid.Empty,
                SeasonId = Guid.Empty,
                ParentIndexNumber = null,
                IndexNumber = null
            };

            var library = new Mock<ILibraryManager>();
            library.Setup(l => l.GetItemById(seasonId)).Returns(season);
            library.Setup(l => l.GetItemById(seriesId)).Returns(series);
            library.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>()))
                .Returns(new List<BaseItem> { ep });
            Episode? updatedEp = null;
            BaseItem? updatedParent = null;
            library.Setup(l => l.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>(), It.IsAny<CancellationToken>()))
                .Callback<BaseItem, BaseItem, ItemUpdateType, CancellationToken>((item, parent, _, _) =>
                {
                    updatedEp = item as Episode;
                    updatedParent = parent;
                })
                .Returns(Task.CompletedTask);

            MetadataRefreshOptions? capturedOpts = null;
            var provider = new Mock<IProviderManager>();
            provider.Setup(p => p.RefreshSingleItem(It.IsAny<BaseItem>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
                .Callback<BaseItem, MetadataRefreshOptions, CancellationToken>((_, opts, _) => capturedOpts = opts)
                .ReturnsAsync(ItemUpdateType.MetadataEdit);

            var dirService = new Mock<IDirectoryService>();

            var repaired = await EpisodeNumberRepairHelper.RepairMissingEpisodeNumbersInDbAsync(
                library.Object,
                NullLogger.Instance,
                CancellationToken.None,
                provider.Object,
                dirService.Object);

            repaired.Should().Be(1);
            updatedEp.Should().NotBeNull();
            updatedEp!.SeriesId.Should().Be(seriesId);
            updatedEp.SeasonId.Should().Be(seasonId);
            updatedEp.ParentIndexNumber.Should().Be(1);
            updatedEp.IndexNumber.Should().Be(1);
            updatedParent.Should().BeSameAs(season);
            capturedOpts.Should().NotBeNull();
            capturedOpts!.ReplaceAllMetadata.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void ResolveEligibleTopParentIds_ShouldExcludeExternalRootsAndPrioritizeLocalDirectRoots()
    {
        var serienId = Guid.NewGuid();
        var youtubeId = Guid.NewGuid();
        var tvPhysId = Guid.NewGuid();
        var animekaiPhysId = Guid.NewGuid();
        var embyPhysId = Guid.NewGuid();
        var ytPhysId = Guid.NewGuid();

        var serienFolder = new CollectionFolder
        {
            Id = serienId,
            Name = "Serien",
            PhysicalFolderIds = new[] { tvPhysId, animekaiPhysId, embyPhysId }
        };
        var ytFolder = new CollectionFolder
        {
            Id = youtubeId,
            Name = "YouTube",
            PhysicalFolderIds = new[] { ytPhysId }
        };

        var library = new Mock<ILibraryManager>();
        library.Setup(l => l.GetVirtualFolders()).Returns(new List<VirtualFolderInfo>
        {
            new() { Name = "Serien", ItemId = serienId.ToString() },
            new() { Name = "YouTube", ItemId = youtubeId.ToString() }
        });
        library.Setup(l => l.GetItemById(serienId)).Returns(serienFolder);
        library.Setup(l => l.GetItemById(youtubeId)).Returns(ytFolder);
        library.Setup(l => l.GetItemById(tvPhysId)).Returns(new Folder { Id = tvPhysId, Path = "/data/tv" });
        library.Setup(l => l.GetItemById(animekaiPhysId)).Returns(new Folder { Id = animekaiPhysId, Path = "/data/animekai/tv" });
        library.Setup(l => l.GetItemById(embyPhysId)).Returns(new Folder { Id = embyPhysId, Path = "/data/emby/profiles/blessed-media/tv" });
        library.Setup(l => l.GetItemById(ytPhysId)).Returns(new Folder { Id = ytPhysId, Path = "/data/youtube" });

        var result = EpisodeNumberRepairHelper.ResolveEligibleTopParentIds(library.Object);

        result.Should().Equal(animekaiPhysId, tvPhysId);
    }
}
