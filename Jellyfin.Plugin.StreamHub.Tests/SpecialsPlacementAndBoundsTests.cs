using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class SpecialsPlacementAndBoundsTests
{
    [Fact]
    public void PlaceSeasonZeroSpecials_ShouldStripAllPlacementTagsIncludingDisplaySeasonForFanEdits()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-specials-{Path.GetRandomFileName()}");
        var s0Dir = Path.Combine(tmpDir, "Season 00");
        var s1Dir = Path.Combine(tmpDir, "Season 01");
        Directory.CreateDirectory(s0Dir);
        Directory.CreateDirectory(s1Dir);
        try
        {
            File.WriteAllText(Path.Combine(s1Dir, "ReZero - S01E01.nfo"), """
                <episodedetails><season>1</season><episode>1</episode><aired>2016-04-04</aired></episodedetails>
                """);
            var arcNfo = Path.Combine(s0Dir, "ReZero - S00E101 - [Arc 01] Reunion with the Witch.nfo");
            File.WriteAllText(arcNfo, """
                <episodedetails>
                  <title>Reunion with the Witch (Arc 01)</title>
                  <showtitle>Re:ZERO</showtitle>
                  <season>0</season><episode>101</episode>
                  <displayseason>0</displayseason>
                  <displayepisode>1</displayepisode>
                  <airsbefore_season>1</airsbefore_season>
                  <airsbefore_episode>1</airsbefore_episode>
                  <airsafter_season>1</airsafter_season>
                  <lockdata>true</lockdata>
                </episodedetails>
                """);

            var updated = AnimeInlineSpecialsLinker.PlaceSeasonZeroSpecials(tmpDir);
            updated.Should().Be(1);

            var xml = File.ReadAllText(arcNfo);
            xml.Should().NotContain("<displayseason>");
            xml.Should().NotContain("<displayepisode>");
            xml.Should().NotContain("<airsbefore_season>");
            xml.Should().NotContain("<airsbefore_episode>");
            xml.Should().NotContain("<airsafter_season>");
            xml.Should().Contain("<lockdata>false</lockdata>");
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void PlaceSeasonZeroSpecials_ShouldRecomputeOutOfBoundsOfficialSpecialPlacement()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-oob-sp-{Path.GetRandomFileName()}");
        var s0Dir = Path.Combine(tmpDir, "Season 00");
        var s1Dir = Path.Combine(tmpDir, "Season 01");
        var s4Dir = Path.Combine(tmpDir, "Season 04");
        Directory.CreateDirectory(s0Dir);
        Directory.CreateDirectory(s1Dir);
        Directory.CreateDirectory(s4Dir);
        try
        {
            File.WriteAllText(Path.Combine(s1Dir, "Show - S01E01.strm"), "x");
            File.WriteAllText(Path.Combine(s1Dir, "Show - S01E01.nfo"), """
                <episodedetails><season>1</season><episode>1</episode><aired>2016-04-04</aired></episodedetails>
                """);
            File.WriteAllText(Path.Combine(s4Dir, "Show - S04E05.strm"), "x");
            File.WriteAllText(Path.Combine(s4Dir, "Show - S04E05.nfo"), """
                <episodedetails><season>4</season><episode>5</episode><aired>2026-05-10</aired></episodedetails>
                """);
            var spNfo = Path.Combine(s0Dir, "S00E75 - Break Time [EmbyEpisode-123].nfo");
            File.WriteAllText(spNfo, """
                <episodedetails>
                  <title>Break Time</title>
                  <showtitle>Re:ZERO</showtitle>
                  <season>0</season><episode>75</episode>
                  <aired>2026-05-06</aired>
                  <airsbefore_season>1</airsbefore_season>
                  <airsbefore_episode>55</airsbefore_episode>
                  <displayseason>1</displayseason>
                  <displayepisode>55</displayepisode>
                </episodedetails>
                """);

            var updated = AnimeInlineSpecialsLinker.PlaceSeasonZeroSpecials(tmpDir);
            updated.Should().Be(1);

            var xml = File.ReadAllText(spNfo);
            xml.Should().Contain("<airsbefore_season>4</airsbefore_season>");
            xml.Should().Contain("<airsbefore_episode>5</airsbefore_episode>");
            xml.Should().NotContain("<displayseason>");
            xml.Should().NotContain("<displayepisode>");
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void PlaceSeasonZeroSpecials_ShouldIgnoreOrphanSeasonOneNfoWhenValidatingBounds()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-orphan-nfo-{Path.GetRandomFileName()}");
        var s0Dir = Path.Combine(tmpDir, "Season 00");
        var s1Dir = Path.Combine(tmpDir, "Season 01");
        var s4Dir = Path.Combine(tmpDir, "Season 04");
        Directory.CreateDirectory(s0Dir);
        Directory.CreateDirectory(s1Dir);
        Directory.CreateDirectory(s4Dir);
        try
        {
            File.WriteAllText(Path.Combine(s1Dir, "Show - S01E01.strm"), "x");
            File.WriteAllText(Path.Combine(s1Dir, "Show - S01E01.nfo"), """
                <episodedetails><season>1</season><episode>1</episode><aired>2016-04-04</aired></episodedetails>
                """);
            // Orphan NFO without matching media file must not inflate maxEpBySeason[1].
            File.WriteAllText(Path.Combine(s1Dir, "S01E66 - Orphan.nfo"), """
                <episodedetails><season>1</season><episode>66</episode><aired>2025-03-26</aired></episodedetails>
                """);
            File.WriteAllText(Path.Combine(s4Dir, "Show - S04E05.strm"), "x");
            File.WriteAllText(Path.Combine(s4Dir, "Show - S04E05.nfo"), """
                <episodedetails><season>4</season><episode>5</episode><aired>2026-05-10</aired></episodedetails>
                """);
            var spNfo = Path.Combine(s0Dir, "S00E75 - Break Time [EmbyEpisode-123].nfo");
            File.WriteAllText(spNfo, """
                <episodedetails>
                  <title>Break Time</title>
                  <showtitle>Re:ZERO</showtitle>
                  <season>0</season><episode>75</episode>
                  <aired>2026-05-06</aired>
                  <airsbefore_season>1</airsbefore_season>
                  <airsbefore_episode>55</airsbefore_episode>
                  <displayseason>1</displayseason>
                  <displayepisode>55</displayepisode>
                </episodedetails>
                """);

            var updated = AnimeInlineSpecialsLinker.PlaceSeasonZeroSpecials(tmpDir);
            updated.Should().Be(1);

            var xml = File.ReadAllText(spNfo);
            xml.Should().Contain("<airsbefore_season>4</airsbefore_season>");
            xml.Should().Contain("<airsbefore_episode>5</airsbefore_episode>");
            xml.Should().NotContain("<displayseason>");
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void DeduplicateSeasonZeroMovieLinks_ShouldRemoveSyntheticDuplicateMovieStrm()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-dedup-{Path.GetRandomFileName()}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var embyStrm = Path.Combine(tmpDir, "S00E02 - ReAwakening [EmbyEpisode-d62a33].strm");
            var dupStrm = Path.Combine(tmpDir, "Solo Leveling - S00E06 - Solo Leveling -ReAwakening-.strm");
            var dupNfo = Path.Combine(tmpDir, "Solo Leveling - S00E06 - Solo Leveling -ReAwakening-.nfo");
            File.WriteAllText(embyStrm, "https://example.invalid/emby");
            File.WriteAllText(dupStrm, "https://example.invalid/movie");
            File.WriteAllText(dupNfo, "<episodedetails><title>ReAwakening</title></episodedetails>");

            var removed = AnimeInlineSpecialsLinker.DeduplicateSeasonZeroMovieLinks(tmpDir, "Solo Leveling");
            removed.Should().Be(1);
            File.Exists(embyStrm).Should().BeTrue();
            File.Exists(dupStrm).Should().BeFalse();
            File.Exists(dupNfo).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void FindOutOfBoundsEmbyEpisodeFiles_ShouldCatchS01E25AndPhantomS02E14()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-bounds-{Path.GetRandomFileName()}");
        var s1Dir = Path.Combine(tmpDir, "Season 01");
        var s2Dir = Path.Combine(tmpDir, "Season 02");
        Directory.CreateDirectory(s1Dir);
        Directory.CreateDirectory(s2Dir);
        try
        {
            var s1e12 = Path.Combine(s1Dir, "Solo Leveling - S01E12 - Arise.strm");
            var s1e25 = Path.Combine(s1Dir, "S01E25 - S1E25 - On to the Next Target [EmbyEpisode-aaa].strm");
            var s2e13 = Path.Combine(s2Dir, "Solo Leveling - S02E13 - On to the Next Target.strm");
            var s2e14 = Path.Combine(s2Dir, "S02E14 - Episode 14 [EmbyEpisode-bbb].strm");
            File.WriteAllText(s1e12, "x");
            File.WriteAllText(s1e25, "x");
            File.WriteAllText(s2e13, "x");
            File.WriteAllText(s2e14, "x");

            var bounds = new Dictionary<int, SeasonBounds>
            {
                [1] = new(12, new DateTime(2024, 3, 31, 0, 0, 0, DateTimeKind.Utc)),
                [2] = new(13, new DateTime(2025, 3, 30, 0, 0, 0, DateTimeKind.Utc))
            };

            var foundWithBounds = EmbyEpisodeBoundsGuard.FindOutOfBoundsEmbyEpisodeFiles(tmpDir, bounds, new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc));
            foundWithBounds.Should().Contain(s1e25);
            foundWithBounds.Should().Contain(s2e14);
            foundWithBounds.Should().NotContain(s1e12);
            foundWithBounds.Should().NotContain(s2e13);

            var foundOffline = EmbyEpisodeBoundsGuard.FindOutOfBoundsEmbyEpisodeFiles(tmpDir, null, new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc));
            foundOffline.Should().Contain(s1e25);
            foundOffline.Should().NotContain(s1e12);
            foundOffline.Should().NotContain(s2e13);
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }
}
