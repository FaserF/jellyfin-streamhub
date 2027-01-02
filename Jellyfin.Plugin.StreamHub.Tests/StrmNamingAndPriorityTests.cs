using System;
using System.IO;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class StrmNamingAndPriorityTests : IDisposable
{
    private readonly string _tempDir;

    public StrmNamingAndPriorityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"streamhub-strm-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void BuildTaggedStrmBaseName_IsIdempotentAndTagsProperly()
    {
        var dual = StrmNamingHelper.BuildTaggedStrmBaseName("Show (2019) - S01E01 - Pilot", hasDub: true, hasSub: true);
        Assert.Equal("Show (2019) - S01E01 - Pilot [WEBDL-1080p][Dual Audio][STRM]", dual);
        Assert.Equal(dual, StrmNamingHelper.BuildTaggedStrmBaseName(dual, hasDub: true, hasSub: true));

        var subOnly = StrmNamingHelper.BuildTaggedStrmBaseName("Show (2019) - S01E02 - Sub", hasDub: false, hasSub: true);
        Assert.Equal("Show (2019) - S01E02 - Sub [WEBDL-1080p][STRM]", subOnly);
        Assert.Equal(subOnly, StrmNamingHelper.BuildTaggedStrmBaseName(subOnly, hasDub: false, hasSub: true));

        var enOnly = StrmNamingHelper.BuildTaggedStrmBaseName("Show (2019) - S01E03 - Dub", hasDub: true, hasSub: false);
        Assert.Equal("Show (2019) - S01E03 - Dub [WEBDL-1080p][EN][STRM]", enOnly);
    }

    [Fact]
    public void EnsureTaggedStrmFilesInDirectory_RenamesStrmAndCompanions_SkipsTrailer()
    {
        var animeKaiDir = Path.Combine(_tempDir, "animekai", "tv", "Bookworm");
        var seasonDir = Path.Combine(animeKaiDir, "Season 01");
        Directory.CreateDirectory(seasonDir);

        var oldStem = "Bookworm (2019) - S01E01 - Winter";
        File.WriteAllText(Path.Combine(seasonDir, $"{oldStem}.strm"), "https://example.local/AnimeKai/Stream/consumet/animekai/ep1.mkv");
        File.WriteAllText(Path.Combine(seasonDir, $"{oldStem}.nfo"), "<episodedetails/>");
        File.WriteAllBytes(Path.Combine(seasonDir, $"{oldStem}-thumb.jpg"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(animeKaiDir, "trailer.strm"), "https://example.local/trailer");

        var renamed = StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(animeKaiDir, dryRun: false);
        Assert.Equal(1, renamed);

        var expectedStem = $"{oldStem} [WEBDL-1080p][Dual Audio][STRM]";
        Assert.True(File.Exists(Path.Combine(seasonDir, $"{expectedStem}.strm")));
        Assert.True(File.Exists(Path.Combine(seasonDir, $"{expectedStem}.nfo")));
        Assert.True(File.Exists(Path.Combine(seasonDir, $"{expectedStem}-thumb.jpg")));
        Assert.True(File.Exists(Path.Combine(animeKaiDir, "trailer.strm")));

        // Second pass is idempotent
        Assert.Equal(0, StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(animeKaiDir, dryRun: false));
    }

    [Theory]
    [InlineData("/data/tv/Golden Time (2013)", false)]
    [InlineData("/data/emby/profiles/blessed-media/tv/Show [EmbySeries-123]", false)]
    [InlineData("/data/animekai/tv/Show/Season 01/S01E01 [EmbyEpisode-abc].strm", false)]
    [InlineData("/data/merged/tv/Show", false)]
    [InlineData("/data/animekai/tv/Show", true)]
    public void IsAllowedRetroactiveRenamePath_EnforcesAnimeKaiOnly(string path, bool expected)
    {
        Assert.Equal(expected, StrmNamingHelper.IsAllowedRetroactiveRenamePath(path));
    }

    [Fact]
    public void EnsureTaggedStrmFilesInDirectory_RefusesDataTvAndEmbyProfilePaths()
    {
        var tvDir = Path.Combine(_tempDir, "data", "tv", "Golden Time (2013)", "Season 01");
        var embyDir = Path.Combine(_tempDir, "emby", "profiles", "blessed-media", "tv", "Heavy Knight", "Season 01");
        Directory.CreateDirectory(tvDir);
        Directory.CreateDirectory(embyDir);

        var tvStrm = Path.Combine(tvDir, "Golden Time (2013) - S01E01 - Episode 1.strm");
        var embyStrm = Path.Combine(embyDir, "S01E01 - Pilot [EmbyEpisode-abc].strm");
        File.WriteAllText(tvStrm, "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/8129.mkv");
        File.WriteAllText(embyStrm, "http://127.0.0.1:8096/Emby/Stream/abc");

        Assert.Equal(0, StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(tvDir, dryRun: false));
        Assert.Equal(0, StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(embyDir, dryRun: false));
        Assert.True(File.Exists(tvStrm));
        Assert.True(File.Exists(embyStrm));
    }

    [Fact]
    public void AdoptOrphanedUntaggedNfosInDirectory_ReplacesFilenameLikeTaggedNfo()
    {
        var seasonDir = Path.Combine(_tempDir, "data", "animekai", "tv", "Potions", "Season 01");
        Directory.CreateDirectory(seasonDir);

        var stem = "I Shall Survive Using Potions! - S01E01";
        var taggedStem = $"{stem} [WEBDL-1080p][Dual Audio][STRM]";
        File.WriteAllText(Path.Combine(seasonDir, $"{taggedStem}.strm"), "https://example.invalid/stream");
        File.WriteAllText(Path.Combine(seasonDir, $"{taggedStem}.nfo"), $"<episodedetails><title>{taggedStem}</title></episodedetails>");
        File.WriteAllText(Path.Combine(seasonDir, $"{stem}.nfo"), "<episodedetails><title>Perks of Reincarnation, Please!</title></episodedetails>");

        var fixedCount = StrmNamingHelper.AdoptOrphanedUntaggedNfosInDirectory(seasonDir, dryRun: false);

        Assert.Equal(1, fixedCount);
        Assert.False(File.Exists(Path.Combine(seasonDir, $"{stem}.nfo")));
        Assert.Contains("Perks of Reincarnation, Please!", File.ReadAllText(Path.Combine(seasonDir, $"{taggedStem}.nfo")));
    }

    [Fact]
    public async System.Threading.Tasks.Task WriteMultiVersionStrmAsync_PreservesExistingUntaggedStrmOutsideAnimeKai()
    {
        var tvDir = Path.Combine(_tempDir, "data", "tv", "Golden Time (2013)", "Season 01");
        Directory.CreateDirectory(tvDir);

        var baseName = "Golden Time (2013) - S01E01 - Episode 1";
        var existingStrm = Path.Combine(tvDir, $"{baseName}.strm");
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(existingStrm, "http://127.0.0.1:8096/old.mkv", ct);

        await Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetMetadataEnricher.WriteMultiVersionStrmAsync(
            tvDir,
            baseName,
            "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/8129.mkv",
            hasDub: true,
            ct);

        Assert.True(File.Exists(existingStrm));
        Assert.Equal("http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/8129.mkv", await File.ReadAllTextAsync(existingStrm, ct));
        Assert.False(File.Exists(Path.Combine(tvDir, $"{baseName} [WEBDL-1080p][Dual Audio][STRM].strm")));
    }

    [Fact]
    public void CleanupDuplicateEpisodeAndMovieFiles_KeepsTaggedStrmsAndEmbyPointers()
    {
        var seasonDir = Path.Combine(_tempDir, "Season 01");
        Directory.CreateDirectory(seasonDir);
        var taggedEp = Path.Combine(seasonDir, "Show - S01E01 - Pilot [WEBDL-1080p][Dual Audio][STRM].strm");
        var embyEp = Path.Combine(seasonDir, "S01E01 - Pilot [EmbyEpisode-123].strm");
        var staleEp = Path.Combine(seasonDir, "OldShow - S01E01 - Old.strm");
        File.WriteAllText(taggedEp, "u1");
        File.WriteAllText(embyEp, "u2");
        File.WriteAllText(staleEp, "u3");

        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetEpisodeFallbackEnricher.CleanupDuplicateEpisodeFiles(
            seasonDir, 1, 1, "Show - S01E01 - Pilot", splitMulti: false);

        Assert.True(File.Exists(taggedEp));
        Assert.True(File.Exists(embyEp));
        Assert.False(File.Exists(staleEp));

        var movieDir = Path.Combine(_tempDir, "Movie");
        Directory.CreateDirectory(movieDir);
        var taggedMov = Path.Combine(movieDir, "Movie (2024) [WEBDL-1080p][STRM].strm");
        var embyMov = Path.Combine(movieDir, "Movie (2024) [EmbyMovie-abc].strm");
        var staleMov = Path.Combine(movieDir, "StaleMovie.strm");
        File.WriteAllText(taggedMov, "m1");
        File.WriteAllText(embyMov, "m2");
        File.WriteAllText(staleMov, "m3");

        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetEpisodeFallbackEnricher.CleanupDuplicateMovieFiles(
            movieDir, "Movie (2024)");

        Assert.True(File.Exists(taggedMov));
        Assert.True(File.Exists(embyMov));
        Assert.False(File.Exists(staleMov));
    }

    [Fact]
    public void CollapseDuplicateStrmsInDir_PreservesEmbyPointersAndSkipsEmbyProfiles()
    {
        var tvSeasonDir = Path.Combine(_tempDir, "data", "tv", "Show", "Season 01");
        Directory.CreateDirectory(tvSeasonDir);
        var embyEp = Path.Combine(tvSeasonDir, "S01E01 - Pilot [EmbyEpisode-999].strm");
        var consumetEp = Path.Combine(tvSeasonDir, "Show - S01E01 - Pilot.strm");
        File.WriteAllText(embyEp, "https://stream.example/emby");
        File.WriteAllText(consumetEp, "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/1.mkv");

        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.CollapseDuplicateStrmsInDir(
            tvSeasonDir, isSeasonDir: true);

        Assert.True(File.Exists(embyEp));
        Assert.True(File.Exists(consumetEp));

        var embyProfileDir = Path.Combine(_tempDir, "data", "emby", "profiles", "blessed-media", "tv", "Show", "Season 01");
        Directory.CreateDirectory(embyProfileDir);
        var dup1 = Path.Combine(embyProfileDir, "Show - S01E01 - Pilot - [English (Dub)].strm");
        var dup2 = Path.Combine(embyProfileDir, "Show - S01E01 - Pilot - [Japanese (Sub)].strm");
        File.WriteAllText(dup1, "u1");
        File.WriteAllText(dup2, "u2");

        var collapsed = Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.CollapseDuplicateStrmsInDir(
            embyProfileDir, isSeasonDir: true);

        Assert.Equal(0, collapsed);
        Assert.True(File.Exists(dup1));
        Assert.True(File.Exists(dup2));
    }

    [Fact]
    public void CanonicalizeReleaseEpisodeFileNames_SkipsDataTvAndEmbyProfiles()
    {
        var tvRoot = Path.Combine(_tempDir, "data", "tv");
        var tvSeason = Path.Combine(tvRoot, "My Show (2024)", "Season 01");
        Directory.CreateDirectory(tvSeason);
        var rawFile = Path.Combine(tvSeason, "My.Show.S01E01.1080p.WEB-DL.strm");
        File.WriteAllText(rawFile, "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/10.mkv");

        var renamed = Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper.CanonicalizeReleaseEpisodeFileNames(
            [tvRoot], Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.Equal(0, renamed);
        Assert.True(File.Exists(rawFile));
    }
}
