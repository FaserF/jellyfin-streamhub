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
        var seasonDir = Path.Combine(_tempDir, "Season 01");
        Directory.CreateDirectory(seasonDir);

        var oldStem = "Bookworm (2019) - S01E01 - Winter";
        File.WriteAllText(Path.Combine(seasonDir, $"{oldStem}.strm"), "https://example.local/AnimeKai/Stream/consumet/animekai/ep1.mkv");
        File.WriteAllText(Path.Combine(seasonDir, $"{oldStem}.nfo"), "<episodedetails/>");
        File.WriteAllBytes(Path.Combine(seasonDir, $"{oldStem}-thumb.jpg"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(_tempDir, "trailer.strm"), "https://example.local/trailer");

        var renamed = StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(_tempDir, dryRun: false);
        Assert.Equal(1, renamed);

        var expectedStem = $"{oldStem} [WEBDL-1080p][Dual Audio][STRM]";
        Assert.True(File.Exists(Path.Combine(seasonDir, $"{expectedStem}.strm")));
        Assert.True(File.Exists(Path.Combine(seasonDir, $"{expectedStem}.nfo")));
        Assert.True(File.Exists(Path.Combine(seasonDir, $"{expectedStem}-thumb.jpg")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "trailer.strm")));

        // Second pass is idempotent
        Assert.Equal(0, StrmNamingHelper.EnsureTaggedStrmFilesInDirectory(_tempDir, dryRun: false));
    }
}
