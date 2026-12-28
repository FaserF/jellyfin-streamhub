using System;
using System.Linq;
using System.IO;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.ScheduledTasks;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class HygieneAndDedupFixTests
{
    [Fact]
    public void IsBrokenEpisodeNfo_ShouldFlagLockedNfoWithEmptyStreamDetails()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"streamhub_nfo_{Guid.NewGuid():N}.nfo");
        try
        {
            File.WriteAllText(tmp, """
                <?xml version="1.0" encoding="utf-8" standalone="yes"?>
                <episodedetails>
                  <plot>Rakuro fights the Ravenous Python.</plot>
                  <lockdata>true</lockdata>
                  <title>A Peculiar One</title>
                  <showtitle>Shangri-La Frontier</showtitle>
                  <season>1</season>
                  <episode>2</episode>
                  <fileinfo>
                    <streamdetails />
                  </fileinfo>
                </episodedetails>
                """);

            ConsumetLibraryHygieneHelper.IsBrokenEpisodeNfo(tmp).Should().BeTrue();
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void UnlockLockedEpisodeNfos_ShouldRewriteLockdataTrueToFalse()
    {
        var root = Path.Combine(Path.GetTempPath(), $"streamhub_unlock_{Guid.NewGuid():N}");
        var seasonDir = Path.Combine(root, "Shangri-La Frontier", "Season 01");
        Directory.CreateDirectory(seasonDir);
        try
        {
            var nfo = Path.Combine(seasonDir, "S01E02.nfo");
            File.WriteAllText(nfo, "<episodedetails><lockdata>true</lockdata><title>Test</title></episodedetails>");

            var count = ConsumetLibraryHygieneHelper.UnlockLockedEpisodeNfos(new[] { root }, NullLogger.Instance);
            count.Should().Be(1);
            File.ReadAllText(nfo).Should().Contain("<lockdata>false</lockdata>");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BuildTvShowNfo_ShouldNeverEmitLockdataTrue()
    {
        var xml = AnimeNfoBuilder.BuildTvShowNfo(
            title: "Shangri-La Frontier",
            plot: "A valid plot about a trash game hunter.",
            tvdbId: "430001",
            year: 2023);

        xml.Should().Contain("<lockdata>false</lockdata>");
        xml.Should().NotContain("<lockdata>true</lockdata>");
    }

    [Fact]
    public void PruneStrmsCoveredByLocalVideos_ShouldDeleteDuplicateDexterSeries()
    {
        var root = Path.Combine(Path.GetTempPath(), $"streamhub_localwin_{Guid.NewGuid():N}");
        var localTv = Path.Combine(root, "local-tv");
        var dexterTv = Path.Combine(root, "dexter-tv");
        var localShow = Path.Combine(localTv, "Magical Explorer (2026)", "Season 01");
        var dexterShow = Path.Combine(dexterTv, "Magical Explorer (2026) [tmdbid-335194]", "Season 01");
        var uniqueDexter = Path.Combine(dexterTv, "Unique Show (2026) [tmdbid-999999]", "Season 01");
        Directory.CreateDirectory(localShow);
        Directory.CreateDirectory(dexterShow);
        Directory.CreateDirectory(uniqueDexter);
        try
        {
            File.WriteAllText(Path.Combine(localShow, "Magical.Explorer.S01E01.mkv"), "mkv");
            File.WriteAllText(Path.Combine(dexterShow, "Magical Explorer - S01E01.strm"), "https://example.invalid/1");
            File.WriteAllText(Path.Combine(uniqueDexter, "Unique Show - S01E01.strm"), "https://example.invalid/2");

            var removed = PruneDynamicAnimeStrmTask.PruneStrmsCoveredByLocalVideos(
                new[] { dexterTv },
                new[] { localTv },
                NullLogger.Instance);

            removed.Should().Be(1);
            Directory.Exists(Path.Combine(dexterTv, "Magical Explorer (2026) [tmdbid-335194]")).Should().BeFalse();
            Directory.Exists(Path.Combine(dexterTv, "Unique Show (2026) [tmdbid-999999]")).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CollapseMediathekStreamDuplicates_ShouldDeleteMediathekDuplicateWhenCanonicalExists()
    {
        var root = Path.Combine(Path.GetTempPath(), $"streamhub_meddup_{Guid.NewGuid():N}");
        var seasonDir = Path.Combine(root, "Attack on Titan", "Season 00");
        Directory.CreateDirectory(seasonDir);
        try
        {
            var canonical = Path.Combine(seasonDir, "S00E08 - Chibi [EmbyEpisode-abc].strm");
            var dupMed = Path.Combine(seasonDir, "S00E08 - Chibi [EmbyEpisode-abc] - [Mediathek Stream].strm");
            var dupMedNfo = Path.Combine(seasonDir, "S00E08 - Chibi [EmbyEpisode-abc] - [Mediathek Stream].nfo");
            var uniqueMed = Path.Combine(seasonDir, "S00E99 - Unique [EmbyEpisode-xyz] - [Mediathek Stream].strm");
            File.WriteAllText(canonical, "https://example.invalid/1");
            File.WriteAllText(dupMed, "https://example.invalid/1");
            File.WriteAllText(dupMedNfo, "<episodedetails/>");
            File.WriteAllText(uniqueMed, "https://example.invalid/99");

            var removed = ConsumetLibraryHygieneHelper.CollapseMediathekStreamDuplicates(new[] { root }, NullLogger.Instance);
            removed.Should().Be(1);
            File.Exists(canonical).Should().BeTrue();
            File.Exists(dupMed).Should().BeFalse();
            File.Exists(dupMedNfo).Should().BeFalse();
            File.Exists(uniqueMed).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PruneStrmsCoveredByLocalVideos_ShouldMergeMissingEpisodesAndDeleteJunkRecap()
    {
        var root = Path.Combine(Path.GetTempPath(), $"streamhub_merge_{Guid.NewGuid():N}");
        var localTv = Path.Combine(root, "local-tv");
        var dexterTv = Path.Combine(root, "dexter-tv");
        var localShow = Path.Combine(localTv, "Magical Explorer (2026)", "Season 01");
        var dexterShow = Path.Combine(dexterTv, "Magical Explorer (2026) [tmdbid-335194]", "Season 01");
        var junkRecap = Path.Combine(dexterTv, "Is it wrong to try to pick up girls in a dungeon iv play back", "Season 01");
        Directory.CreateDirectory(localShow); Directory.CreateDirectory(dexterShow); Directory.CreateDirectory(junkRecap);
        try
        {
            File.WriteAllText(Path.Combine(localShow, "Magical.Explorer.S01E01.mkv"), "mkv");
            File.WriteAllText(Path.Combine(dexterShow, "Magical Explorer - S01E01.strm"), "http://127.0.0.1:8096/1");
            File.WriteAllText(Path.Combine(dexterShow, "Magical Explorer - S01E07.strm"), "http://127.0.0.1:8096/7");
            File.WriteAllText(Path.Combine(dexterShow, "Magical Explorer - S01E07.nfo"), "<episodedetails/>");
            File.WriteAllText(Path.Combine(junkRecap, "Show - S01E01.strm"), "http://127.0.0.1:8096/recap");
            var removed = PruneDynamicAnimeStrmTask.PruneStrmsCoveredByLocalVideos(new[] { dexterTv }, new[] { localTv }, NullLogger.Instance);
            removed.Should().Be(2);
            File.Exists(Path.Combine(localShow, "Magical Explorer - S01E07.strm")).Should().BeTrue();
            Directory.Exists(Path.Combine(dexterTv, "Is it wrong to try to pick up girls in a dungeon iv play back")).Should().BeFalse();
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RewriteHairpinLoopbackStrms_ShouldRestoreLoopbackToPublicHostForRemoteDirectPlay()
    {
        var root = Path.Combine(Path.GetTempPath(), $"streamhub_loop_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var strm = Path.Combine(root, "S01E01.strm");
            File.WriteAllText(strm, "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/150048.mkv\n");
            var count = PruneDynamicAnimeStrmTask.RewriteHairpinLoopbackStrms(new[] { root }, "https://public.example.invalid", NullLogger.Instance);
            count.Should().Be(1);
            File.ReadAllText(strm).Trim().Should().Be("https://public.example.invalid/AnimeKai/Stream/consumet/hianime/150048.mkv");

            var secondPass = PruneDynamicAnimeStrmTask.RewriteHairpinLoopbackStrms(new[] { root }, "https://public.example.invalid", NullLogger.Instance);
            secondPass.Should().Be(0);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
