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
    public void CollapseDuplicateSpecialStrms_RemovesMovieDuplicateAgainstBdMkv()
    {
        var specDir = Path.Combine(_tempRoot, "Slime", "Season 00");
        Directory.CreateDirectory(specDir);
        var mkv = Path.Combine(specDir, "[Metal] That Time I Got Reincarnated as a Slime the Movie Scarlet Bond - S00E09 (BD 1920x1080 HEVC OPUS) [301FDCF2].mkv");
        var dupStrm = Path.Combine(specDir, "That Time I Got Reincarnated as a Slime - S00E21 - That Time I Got Reincarnated as a Slime the Movie: Scarlet Bond.strm");
        var dupNfo = Path.ChangeExtension(dupStrm, ".nfo");
        File.WriteAllText(mkv, "mkv");
        File.WriteAllText(dupStrm, "https://stream.example/StreamHub/DirectStream/anime?aniListId=139498&ep=1");
        File.WriteAllText(dupNfo, "<episodedetails />");

        var removed = ConsumetLibraryHygieneHelper.CollapseDuplicateSpecialStrms(specDir, "That Time I Got Reincarnated as a Slime", NullLogger.Instance);

        Assert.Equal(1, removed);
        Assert.True(File.Exists(mkv));
        Assert.False(File.Exists(dupStrm));
        Assert.False(File.Exists(dupNfo));
    }

    [Fact]
    public void RemoveStaleAnimeKaiStubTvShowNfos_DeletesOnlyEmptyPlotAnimeKaiStubs()
    {
        var localTv = Path.Combine(_tempRoot, "local", "tv");
        var stubDir = Path.Combine(localTv, "The Apothecary Diaries");
        var goodDir = Path.Combine(localTv, "Frieren");
        Directory.CreateDirectory(stubDir);
        Directory.CreateDirectory(goodDir);

        var stubNfo = Path.Combine(stubDir, "tvshow.nfo");
        var goodNfo = Path.Combine(goodDir, "tvshow.nfo");
        File.WriteAllText(stubNfo, "<tvshow><title>Kusuriya no hitorigoto</title><plot></plot><studio>Anime Kai &amp; Fan-Edits</studio></tvshow>");
        File.WriteAllText(goodNfo, "<tvshow><title>Frieren</title><plot>A rich overview.</plot><studio>Madhouse</studio></tvshow>");

        var removed = Jellyfin.Plugin.StreamHub.ScheduledTasks.LibraryMetadataRepairTask.RemoveStaleAnimeKaiStubTvShowNfos(new[] { localTv }, NullLogger.Instance);

        Assert.Equal(1, removed);
        Assert.False(File.Exists(stubNfo));
        Assert.True(File.Exists(goodNfo));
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
              <fileinfo>
                <streamdetails>
                  <video><codec>h264</codec></video>
                </streamdetails>
              </fileinfo>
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
    public void RelocateRootLevelSeasonEpisodes_MovesFlatEpisodesIntoSeasonFolder()
    {
        var tvRoot = Path.Combine(_tempRoot, "animekai", "tv", "tv-root-relocate");
        var showDir = Path.Combine(tvRoot, "Reincarnated as a Sword (2022)");
        Directory.CreateDirectory(showDir);
        var flat = Path.Combine(showDir, "Reincarnated as a Sword (2022) - S01E01 - Catgirl Meets Sword.strm");
        var flatNfo = Path.ChangeExtension(flat, ".nfo");
        File.WriteAllText(flat, "https://example/stream.mkv");
        File.WriteAllText(flatNfo, "<episodedetails><title>Catgirl Meets Sword</title><season>1</season><episode>1</episode></episodedetails>");

        var moved = ConsumetLibraryHygieneHelper.RelocateRootLevelSeasonEpisodes(new[] { tvRoot }, NullLogger.Instance);

        Assert.Equal(1, moved);
        Assert.False(File.Exists(flat));
        var expectedStrm = Path.Combine(showDir, "Season 01", "Reincarnated as a Sword (2022) - S01E01 - Catgirl Meets Sword.strm");
        Assert.True(File.Exists(expectedStrm));
        Assert.True(File.Exists(Path.ChangeExtension(expectedStrm, ".nfo")));
    }

    [Fact]
    public void CanonicalizeReleaseEpisodeFileNames_RenamesRawReleaseStrmAndWritesMinimalNfo()
    {
        var tvRoot = Path.Combine(_tempRoot, "animekai", "tv", "tv-canonical-rename");
        var seasonDir = Path.Combine(tvRoot, "Reincarnated as a Sword (2022)", "Season 02");
        Directory.CreateDirectory(seasonDir);
        var rawBase = "Reincarnated.as.a.Sword.S02E08.The.Island.Kingdoms.Got.Problems.1080p.HIDIVE.WEB-DL.DUAL.AAC2.0.H.264.ESub-ToonsHub";
        var rawStrm = Path.Combine(seasonDir, rawBase + ".strm");
        var rawThumb = Path.Combine(seasonDir, rawBase + "-thumb.jpg");
        File.WriteAllText(rawStrm, "https://example/stream");
        File.WriteAllText(rawThumb, "jpg");

        var renamed = ConsumetLibraryHygieneHelper.CanonicalizeReleaseEpisodeFileNames(new[] { tvRoot }, NullLogger.Instance);

        Assert.Equal(1, renamed);
        Assert.False(File.Exists(rawStrm));
        var expectedBase = "Reincarnated as a Sword (2022) - S02E08 - The Island Kingdoms Got Problems";
        var expectedStrm = Path.Combine(seasonDir, expectedBase + ".strm");
        Assert.True(File.Exists(expectedStrm));
        Assert.True(File.Exists(Path.Combine(seasonDir, expectedBase + "-thumb.jpg")));
        var nfoText = File.ReadAllText(Path.Combine(seasonDir, expectedBase + ".nfo"));
        Assert.Contains("<title>The Island Kingdoms Got Problems</title>", nfoText);
        Assert.Contains("<season>2</season>", nfoText);
        Assert.Contains("<episode>8</episode>", nfoText);
    }

    [Fact]
    public void CanonicalizeReleaseEpisodeFileNames_WritesNfoForCanonicalStrmMissingSidecar()
    {
        var tvRoot = Path.Combine(_tempRoot, "animekai", "tv", "tv-canonical-nfo");
        var seasonDir = Path.Combine(tvRoot, "Reincarnated as a Sword (2022)", "Season 02");
        Directory.CreateDirectory(seasonDir);
        var baseName = "Reincarnated as a Sword (2022) - S02E12 - 024 - The Last Supper of Curry [WEBDL-1080p][AAC 2.0][JA][x264 8bit]-Erai-raws";
        File.WriteAllText(Path.Combine(seasonDir, baseName + ".strm"), "https://example/stream");

        var renamed = ConsumetLibraryHygieneHelper.CanonicalizeReleaseEpisodeFileNames(new[] { tvRoot }, NullLogger.Instance);

        Assert.Equal(0, renamed);
        var nfoText = File.ReadAllText(Path.Combine(seasonDir, baseName + ".nfo"));
        Assert.Contains("<title>The Last Supper of Curry</title>", nfoText);
        Assert.Contains("<season>2</season>", nfoText);
        Assert.Contains("<episode>12</episode>", nfoText);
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

    [Fact]
    public void SeerrRequestGuard_ProtectsRequestedIdsByDefault()
    {
        var ids = new CanonicalTvRootHelper.SeriesIds("96677", "375921", null, null);
        var protectedTmdb = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "96677" };
        var protectedTvdb = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.True(SeerrRequestGuard.IsProtected(ids, allowDeleteRequestedMedia: false, protectedTmdb, protectedTvdb));
        Assert.False(SeerrRequestGuard.IsProtected(ids, allowDeleteRequestedMedia: true, protectedTmdb, protectedTvdb));
    }

    [Fact]
    public void PruneExcludedFolders_RespectsSeerrGuardAndWritesTombstone()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv-guard");
        var protectedShow = Path.Combine(tvRoot, "Lupin (2021)");
        var unprotectedShow = Path.Combine(tvRoot, "Gate Keepers 21");
        Directory.CreateDirectory(protectedShow);
        Directory.CreateDirectory(unprotectedShow);

        var tombstones = new System.Collections.Generic.List<string>();
        var removed = ConsumetLibraryHygieneHelper.PruneExcludedFolders(
            new[] { tvRoot },
            new[] { "lupin", "gate-keepers" },
            NullLogger.Instance,
            isProtected: dir => dir.Contains("Lupin", StringComparison.OrdinalIgnoreCase),
            onDelete: (path, _, _) => tombstones.Add(path));

        Assert.Equal(1, removed);
        Assert.True(Directory.Exists(protectedShow));
        Assert.False(Directory.Exists(unprotectedShow));
        Assert.Single(tombstones);
    }

    [Fact]
    public void SeerrRequestGuard_WritesAndReadsTombstones()
    {
        var dataDir = Path.Combine(_tempRoot, "tombstone-data");
        SeerrRequestGuard.AppendTombstone(dataDir, "/data/tv/Example", "excluded", new CanonicalTvRootHelper.SeriesIds("123", "456", null, null));

        var entries = SeerrRequestGuard.ReadTombstones(dataDir);
        Assert.Single(entries);
        Assert.Equal("/data/tv/Example", entries[0].Path);
        Assert.Equal("123", entries[0].TmdbId);
    }

    [Fact]
    public void RelocateMisfiledSequelEpisodes_IgnoresEpisodeTitlePart2AndEmbyFiles()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv-part2");
        var s1 = Path.Combine(tvRoot, "New Girl (2011)", "Season 01");
        Directory.CreateDirectory(s1);
        var part2Title = Path.Combine(s1, "New Girl - S01E18 - Fancyman Part 2.mkv");
        var embyFile = Path.Combine(s1, "S01E05 - Quartet, Part 2 [EmbyEpisode-abc123].strm");
        File.WriteAllText(part2Title, "mkv");
        File.WriteAllText(embyFile, "https://example/emby/stream");

        var moved = ConsumetLibraryHygieneHelper.RelocateMisfiledSequelEpisodes(new[] { tvRoot }, NullLogger.Instance);

        Assert.Equal(0, moved);
        Assert.True(File.Exists(part2Title));
        Assert.True(File.Exists(embyFile));
    }

    [Fact]
    public void DefaultPluginConfiguration_HasNoHardcodedExclusionsAndProtectsSeerrMedia()
    {
        var cfg = new Jellyfin.Plugin.StreamHub.Configuration.PluginConfiguration();
        Assert.True(string.IsNullOrEmpty(cfg.ConsumetExcludedShows));
        Assert.False(cfg.AllowDeleteRequestedMedia);
    }

    [Fact]
    public void FindCanonicalSeriesDir_PrefersFullerAnimeKaiOverSingleStrmTvStub()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv");
        var animeRoot = Path.Combine(_tempRoot, "animekai", "tv");
        var tvStubS1 = Path.Combine(tvRoot, "Golden Time (2013)", "Season 01");
        var animeFullS1 = Path.Combine(animeRoot, "Golden time", "Season 01");
        Directory.CreateDirectory(tvStubS1);
        Directory.CreateDirectory(animeFullS1);

        File.WriteAllText(Path.Combine(tvRoot, "Golden Time (2013)", "tvshow.nfo"), "<tvshow><tmdbid>59810</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(animeRoot, "Golden time", "tvshow.nfo"), "<tvshow><tmdbid>59810</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(tvStubS1, "Golden Time (2013) - S01E13.strm"), "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/8141.mkv");
        for (var ep = 1; ep <= 12; ep++)
        {
            File.WriteAllText(Path.Combine(animeFullS1, $"Golden time - S01E{ep:D2}.strm"), $"http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/{8128 + ep}.mkv");
        }

        var found = CanonicalTvRootHelper.FindCanonicalSeriesDir(
            new[] { tvRoot, animeRoot },
            new CanonicalTvRootHelper.SeriesIds("59810", null, null, null),
            "Golden Time",
            2013);

        Assert.NotNull(found);
        Assert.Contains("Golden time", Path.GetFileName(found), StringComparison.Ordinal);
        Assert.Contains("animekai", found, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConsolidateDuplicateSeriesFolders_PrefersRealVideoFolderOverLargerStrmFolder()
    {
        var tvRoot = Path.Combine(_tempRoot, "tv-real");
        var animeRoot = Path.Combine(_tempRoot, "animekai-real", "tv");
        var realS1 = Path.Combine(tvRoot, "Show Alpha (2024)", "Season 01");
        var strmS1 = Path.Combine(animeRoot, "Show Alpha", "Season 01");
        Directory.CreateDirectory(realS1);
        Directory.CreateDirectory(strmS1);

        File.WriteAllText(Path.Combine(tvRoot, "Show Alpha (2024)", "tvshow.nfo"), "<tvshow><tmdbid>999001</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(animeRoot, "Show Alpha", "tvshow.nfo"), "<tvshow><tmdbid>999001</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(realS1, "Show Alpha - S01E01.mkv"), "real-video-bytes");
        File.WriteAllText(Path.Combine(strmS1, "Show Alpha - S01E01.strm"), "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/1.mkv");
        File.WriteAllText(Path.Combine(strmS1, "Show Alpha - S01E02.strm"), "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/2.mkv");

        var (merged, removedDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(
            new[] { animeRoot, tvRoot },
            NullLogger.Instance);

        Assert.Equal(1, merged);
        Assert.Equal(1, removedDups);
        Assert.Equal(1, removedDirs);
        Assert.True(File.Exists(Path.Combine(realS1, "Show Alpha - S01E01.mkv")));
        Assert.True(File.Exists(Path.Combine(realS1, "Show Alpha - S01E02.strm")));
        Assert.False(Directory.Exists(Path.Combine(animeRoot, "Show Alpha")));
    }

    [Fact]
    public void ConsolidateDuplicateSeriesFolders_MergesAharenStyleDuplicateByImdbIdWithoutLoss()
    {
        var animeRoot = Path.Combine(_tempRoot, "animekai-aharen", "tv");
        var enS1 = Path.Combine(animeRoot, "Aharen-san Is Indecipherable", "Season 01");
        var jaS1 = Path.Combine(animeRoot, "Aharen san wa hakarenai", "Season 01");
        Directory.CreateDirectory(enS1);
        Directory.CreateDirectory(jaS1);

        File.WriteAllText(Path.Combine(animeRoot, "Aharen-san Is Indecipherable", "tvshow.nfo"), "<tvshow><imdb_id>tt16341212</imdb_id><tmdbid>130237</tmdbid></tvshow>");
        File.WriteAllText(Path.Combine(animeRoot, "Aharen san wa hakarenai", "tvshow.nfo"), "<tvshow><imdb_id>tt16341212</imdb_id><tmdbid>130237</tmdbid></tvshow>");
        for (var ep = 1; ep <= 4; ep++)
        {
            File.WriteAllText(Path.Combine(enS1, $"Aharen - S01E{ep:D2}.strm"), $"http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/{ep}.mkv");
        }
        for (var ep = 1; ep <= 3; ep++)
        {
            File.WriteAllText(Path.Combine(jaS1, $"Aharen san wa hakarenai - S01E{ep:D2}.strm"), $"http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/{ep}.mkv");
        }
        File.WriteAllText(Path.Combine(jaS1, "Aharen san wa hakarenai - S01E05.strm"), "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/5.mkv");

        var (merged, removedDups, removedDirs) = CanonicalTvRootHelper.ConsolidateDuplicateSeriesFolders(
            new[] { animeRoot },
            NullLogger.Instance);

        Assert.Equal(1, merged);
        Assert.Equal(3, removedDups);
        Assert.Equal(1, removedDirs);
        Assert.Equal(5, Directory.GetFiles(enS1, "*.strm").Length);
        Assert.False(Directory.Exists(Path.Combine(animeRoot, "Aharen san wa hakarenai")));
    }
}
