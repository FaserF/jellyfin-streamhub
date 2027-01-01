using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class ArrStagingSafetyTests
{
    [Fact]
    public void ResolveStagingBase_AlwaysAppendsStagingSegment()
    {
        var cfg = new PluginConfiguration { ArrDownloadPath = "/data/tv" };
        var staging = ArrStagingHelper.ResolveStagingBase(cfg);
        Assert.True(ArrStagingHelper.IsSafeStagingPath(staging));
        Assert.EndsWith(ArrStagingHelper.StagingDirName, staging, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/data/tv/Failure Frame/Season 01", false)]
    [InlineData("/data/tv/Black Clover/Season 02", false)]
    [InlineData("/data/movies/Some Movie", false)]
    [InlineData("/data/animekai/tv/Foo", false)]
    [InlineData("/data/downloads/animekai/.streamhub-arr-staging/../tv/Foo", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("/data/downloads/animekai/.streamhub-arr-staging/SABnzbd_nzo_123", true)]
    [InlineData("/tmp/arr/.streamhub-arr-staging/job-1", true)]
    public void IsSafeStagingPath_BlocksLiveLibraryFolders(string? path, bool expected)
    {
        Assert.Equal(expected, ArrStagingHelper.IsSafeStagingPath(path));
    }

    [Fact]
    public async Task StageStrmFileAsync_CreatesIsolatedPerJobFolder()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"streamhub-staging-test-{Guid.NewGuid():N}");
        var liveDir = Path.Combine(tmpRoot, "tv", "Failure Frame", "Season 01");
        Directory.CreateDirectory(liveDir);
        var sentinel = Path.Combine(liveDir, "S01E04.mkv");
        await File.WriteAllTextAsync(sentinel, "keep-me", CancellationToken.None);

        try
        {
            var cfg = new PluginConfiguration { ArrDownloadPath = Path.Combine(tmpRoot, "downloads") };
            var jobDir = await ArrStagingHelper.StageStrmFileAsync(
                cfg,
                "SABnzbd_nzo_test1",
                "Failure Frame - S01E01.strm",
                "https://example.test/StreamHub/DirectStream/anime?aniListId=1&ep=1&exp=0&sig=abc",
                CancellationToken.None);

            Assert.True(ArrStagingHelper.IsSafeStagingPath(jobDir));
            Assert.True(File.Exists(Path.Combine(jobDir, "Failure Frame - S01E01.strm")));
            Assert.True(File.Exists(sentinel));

            Directory.Delete(jobDir, recursive: true);
            Assert.True(File.Exists(sentinel));
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
            {
                Directory.Delete(tmpRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void GetSabConfig_UsesStagingDirForAllCategories()
    {
        var syncMock = new Mock<IAnimeSyncService>();
        var libMock = new Mock<ILibraryManager>();
        var svc = new AnimeDownloadEmulationService(syncMock.Object, libMock.Object, NullLogger<AnimeDownloadEmulationService>.Instance);

        var cfg = new PluginConfiguration { ArrDownloadPath = "/data/downloads/animekai" };
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(svc.GetSabConfig(cfg)));
        var miscDir = doc.RootElement.GetProperty("config").GetProperty("misc").GetProperty("complete_dir").GetString();
        Assert.True(ArrStagingHelper.IsSafeStagingPath(miscDir));

        foreach (var cat in doc.RootElement.GetProperty("config").GetProperty("categories").EnumerateArray())
        {
            Assert.Equal(miscDir, cat.GetProperty("dir").GetString());
        }
    }

    [Fact]
    public void StageConsumetStrmFromDirectory_CopiesOnlyMatchedEpisodeIntoStaging()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"streamhub-consumet-stage-{Guid.NewGuid():N}");
        var showDir = Path.Combine(tmpRoot, "tv", "Demo Show");
        var s01Dir = Path.Combine(showDir, "Season 01");
        Directory.CreateDirectory(s01Dir);
        var ep1 = Path.Combine(s01Dir, "Demo Show - S01E01.strm");
        var ep2 = Path.Combine(s01Dir, "Demo Show - S01E02.strm");

        try
        {
            File.WriteAllText(ep1, "https://example.test/ep1");
            File.WriteAllText(ep2, "https://example.test/ep2");
            var cfg = new PluginConfiguration { ArrDownloadPath = Path.Combine(tmpRoot, "downloads") };
            var payload = new NzbPayloadToken("consumet", "hianime", "demo", "Demo Show", "ep-1", 1, 1, null, null, null, false);

            var jobDir = ArrStagingHelper.StageConsumetStrmFromDirectory(cfg, "SABnzbd_nzo_ep1", showDir, payload);
            Assert.True(ArrStagingHelper.IsSafeStagingPath(jobDir));
            Assert.True(File.Exists(Path.Combine(jobDir, "Demo Show - S01E01.strm")));
            Assert.False(File.Exists(Path.Combine(jobDir, "Demo Show - S01E02.strm")));
            Assert.True(File.Exists(ep1));
            Assert.True(File.Exists(ep2));
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
            {
                Directory.Delete(tmpRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ResolveShowDirectory_MatchesBaseFolderWithoutSeasonOrSlugSuffix()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"streamhub-resolve-dir-{Guid.NewGuid():N}");
        var baseDir = Path.Combine(tmpRoot, "The 100 Girlfriends Who Really, Really, Really, Really, REALLY Love You");
        Directory.CreateDirectory(baseDir);

        try
        {
            var resolved = ArrStagingHelper.ResolveShowDirectory(
                tmpRoot,
                "The 100 Girlfriends Who Really, Really, Really, Really, Really Love You Season 2",
                "the-100-girlfriends-who-really-really-really-really-really-love-you-season-2-575");

            Assert.Equal(baseDir, resolved);
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
            {
                Directory.Delete(tmpRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void PruneOldStagingDirs_RemovesExpiredAndKeepsRecent()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"streamhub-prune-test-{Guid.NewGuid():N}");
        var stagingBase = Path.Combine(tmpRoot, ArrStagingHelper.StagingDirName);
        var oldDir = Path.Combine(stagingBase, "SABnzbd_nzo_old");
        var newDir = Path.Combine(stagingBase, "SABnzbd_nzo_new");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(newDir);
        Directory.SetLastWriteTimeUtc(oldDir, DateTime.UtcNow.AddHours(-72));

        try
        {
            var removed = ArrStagingHelper.PruneOldStagingDirs(stagingBase, TimeSpan.FromHours(48));
            Assert.Equal(1, removed);
            Assert.False(Directory.Exists(oldDir));
            Assert.True(Directory.Exists(newDir));
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
            {
                Directory.Delete(tmpRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void GetHistory_RetainsCompletedJobBeyondFiftyNewerFailedJobs()
    {
        var svc = new AnimeDownloadEmulationService(
            syncService: null!,
            libraryManager: null!,
            logger: Microsoft.Extensions.Logging.Abstractions.NullLogger<AnimeDownloadEmulationService>.Instance);

        var baseTime = DateTime.UtcNow.AddHours(-2);
        svc.AddJobForTest(new EmulatedNzbJob
        {
            NzoId = "SABnzbd_nzo_natsume_s05",
            Name = "Natsume S05",
            Category = "streamhub-tv",
            Status = "Completed",
            CreatedUtc = baseTime,
            CompletedUtc = baseTime
        });

        for (var i = 0; i < 60; i++)
        {
            var t = baseTime.AddMinutes(i + 1);
            svc.AddJobForTest(new EmulatedNzbJob
            {
                NzoId = $"SABnzbd_nzo_fail_{i:D3}",
                Name = $"Failed Loop {i}",
                Category = "streamhub-tv",
                Status = "Failed",
                CreatedUtc = t,
                CompletedUtc = t
            });
        }

        var json = System.Text.Json.JsonSerializer.Serialize(svc.GetHistory("streamhub-tv"));
        Assert.Contains("SABnzbd_nzo_natsume_s05", json);
        Assert.Contains("Completed", json);
    }
}
