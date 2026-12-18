using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class CanonicalRootAndHygieneTests : IDisposable
{
    private readonly string _tempRoot;

    public CanonicalRootAndHygieneTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"streamhub-canonical-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void FindCanonicalSeriesDir_MatchesByTmdbIdAcrossRoots()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv");
        var animeRoot = Path.Combine(_tempRoot, "animekai", "tv");
        var canonical = Path.Combine(tvRoot, "As a Reincarnated Aristocrat (2024)");
        var romajiDup = Path.Combine(animeRoot, "Tensei kizoku kantei skill de nariagaru");
        Directory.CreateDirectory(canonical);
        Directory.CreateDirectory(romajiDup);

        File.WriteAllText(Path.Combine(canonical, "tvshow.nfo"), "<tvshow><tmdbid>237150</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(romajiDup, "tvshow.nfo"), "<tvshow><tmdbid>237150</tmdbid></tvshow>");

        var found = CanonicalTvRootHelper.FindCanonicalSeriesDir(
            new[] { animeRoot, tvRoot },
            new CanonicalTvRootHelper.SeriesIds("237150", null, null, null),
            "Tensei kizoku kantei skill de nariagaru");

        Assert.NotNull(found);
        Assert.Contains("As a Reincarnated Aristocrat", found, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConsolidateDuplicateSeriesFolders_MergesUniqueAndRemovesLowerPriorityDup()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv");
        var animeRoot = Path.Combine(_tempRoot, "animekai", "tv");
        var canS1 = Path.Combine(tvRoot, "Easygoing (2026)", "Season 01");
        var dupS1 = Path.Combine(animeRoot, "Easygoing Long Title", "Season 01");
        Directory.CreateDirectory(canS1);
        Directory.CreateDirectory(dupS1);

        File.WriteAllText(Path.Combine(tvRoot, "Easygoing (2026)", "tvshow.nfo"), "<tvshow><tmdbid>288589</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(animeRoot, "Easygoing Long Title", "tvshow.nfo"), "<tvshow><tmdbid>288589</tmdbid></tvshow>");

        var canEp1 = Path.Combine(canS1, "Easygoing - S01E01.strm");
        var dupEp1 = Path.Combine(dupS1, "Easygoing Long - S01E01.strm");
        var dupEp2 = Path.Combine(dupS1, "Easygoing Long - S01E02.strm");
        File.WriteAllText(canEp1, "https://stream.example/StreamHub/DirectStream/anime?aniListId=191205&ep=1");
        File.WriteAllText(dupEp1, "https://stream.example/AnimeKai/Stream/consumet/hianime/15236.mkv");
        File.WriteAllText(dupEp2, "https://stream.example/StreamHub/DirectStream/anime?aniListId=191205&ep=2");

        var (merged, removedDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(
            new[] { tvRoot, animeRoot },
            NullLogger.Instance);

        Assert.Equal(1, merged);
        Assert.Equal(1, removedDups);
        Assert.Equal(1, removedDirs);
        Assert.True(File.Exists(canEp1));
        Assert.True(File.Exists(Path.Combine(canS1, "Easygoing Long - S01E02.strm")));
        Assert.False(Directory.Exists(Path.Combine(animeRoot, "Easygoing Long Title")));
    }

    [Fact]
    public void EpisodeFilePriority_PrefersMkvOverDirectOverEmbyOverConsumet()
    {
        var mkv = Path.Combine(_tempRoot, "S01E01.mkv");
        var direct = Path.Combine(_tempRoot, "S01E01-direct.strm");
        var emby = Path.Combine(_tempRoot, "S01E01 [EmbyEpisode-123].strm");
        var consumet = Path.Combine(_tempRoot, "S01E01-consumet.strm");

        File.WriteAllText(mkv, "fake");
        File.WriteAllText(direct, "https://example/StreamHub/DirectStream/anime?aniListId=1&ep=1");
        File.WriteAllText(emby, "https://example/emby/Videos/123/stream");
        File.WriteAllText(consumet, "https://example/AnimeKai/Stream/consumet/hianime/123.mkv");

        Assert.True(CanonicalTvRootHelper.GetEpisodeFilePriority(mkv) > CanonicalTvRootHelper.GetEpisodeFilePriority(direct));
        Assert.True(CanonicalTvRootHelper.GetEpisodeFilePriority(direct) > CanonicalTvRootHelper.GetEpisodeFilePriority(emby));
        Assert.True(CanonicalTvRootHelper.GetEpisodeFilePriority(emby) > CanonicalTvRootHelper.GetEpisodeFilePriority(consumet));
    }

    [Fact]
    public void IsBrokenEpisodeNfo_DetectsMissingSeasonEpisodeAndLockedIncomplete()
    {
        var broken = Path.Combine(_tempRoot, "broken.nfo");
        var valid = Path.Combine(_tempRoot, "valid.nfo");

        File.WriteAllText(broken, """
            <?xml version="1.0" encoding="utf-8"?>
            <episodedetails>
              <plot />
              <lockdata>true</lockdata>
              <title>Beast Tamer</title>
              <showtitle>Beast Tamer</showtitle>
            </episodedetails>
            """);

        File.WriteAllText(valid, """
            <?xml version="1.0" encoding="utf-8"?>
            <episodedetails>
              <title>Encounter with a Cat Spirit</title>
              <showtitle>Beast Tamer</showtitle>
              <season>1</season>
              <episode>1</episode>
              <plot>Rein meets Kanade in the forest.</plot>
              <lockdata>true</lockdata>
            </episodedetails>
            """);

        Assert.True(ConsumetLibraryHygieneHelper.IsBrokenEpisodeNfo(broken));
        Assert.False(ConsumetLibraryHygieneHelper.IsBrokenEpisodeNfo(valid));
    }

    [Fact]
    public void RelocateMisfiledSequelEpisodes_MovesIiFileFromSeason1ToSeason2()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv");
        var s1 = Path.Combine(tvRoot, "Reincarnated as a Sword (2022)", "Season 01");
        Directory.CreateDirectory(s1);
        var misfiled = Path.Combine(s1, "Reincarnated as a Sword - S01E11 - [Erai-raws].Tensei.Shitara.Ken.Deshita.II-11.mkv");
        File.WriteAllText(misfiled, "mkv");

        var moved = ConsumetLibraryHygieneHelper.RelocateMisfiledSequelEpisodes(new[] { tvRoot }, NullLogger.Instance);

        Assert.Equal(1, moved);
        Assert.False(File.Exists(misfiled));
        var expected = Path.Combine(tvRoot, "Reincarnated as a Sword (2022)", "Season 02", "Reincarnated as a Sword - S02E11 - [Erai-raws].Tensei.Shitara.Ken.Deshita.II-11.mkv");
        Assert.True(File.Exists(expected));
    }

    [Fact]
    public void CollapseDuplicateStrmsInDir_PrefersDirectStreamOverConsumet()
    {
        var s1 = Path.Combine(_tempRoot, "Season 01");
        Directory.CreateDirectory(s1);
        var consumet = Path.Combine(s1, "Show - S01E01 - Cool Title.strm");
        var direct = Path.Combine(s1, "Show - S01E01 - Episode 1.strm");
        File.WriteAllText(consumet, "https://example/AnimeKai/Stream/consumet/hianime/99.mkv");
        File.WriteAllText(direct, "https://example/StreamHub/DirectStream/anime?aniListId=99&ep=1");

        var removed = ConsumetLibraryHygieneHelper.CollapseDuplicateStrmsInDir(s1, isSeasonDir: true);

        Assert.Equal(1, removed);
        Assert.True(File.Exists(direct));
        Assert.False(File.Exists(consumet));
    }

    [Theory]
    [InlineData("Gate Keepers 21", true)]
    [InlineData("NG Knight Lamune & 40", true)]
    [InlineData("Digimon: Digital Monsters 02", true)]
    [InlineData("Banana Fish", false)]
    public void IsExcludedMatch_BlocksNewExclusionsWithoutFalsePositives(string title, bool expected)
    {
        var excluded = new[] { "gate-keepers", "ng-knight", "digimon", "nana" };
        Assert.Equal(expected, ConsumetLibraryHygieneHelper.IsExcludedMatch(excluded, title));
    }
}
