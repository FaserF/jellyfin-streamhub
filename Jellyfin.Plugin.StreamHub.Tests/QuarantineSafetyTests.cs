using System;
using System.IO;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class QuarantineSafetyTests : IDisposable
{
    private readonly string _tempDir;

    public QuarantineSafetyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"streamhub-quarantine-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore temp cleanup race.
        }
    }

    [Theory]
    [InlineData("/data/merged/tv")]
    [InlineData("/data/merged/movies/SomeMovie")]
    [InlineData("/data/cloud_pool/tv")]
    [InlineData("/data/telegram/movies")]
    [InlineData("/data/merged")]
    public void IsRemoteOrMergedPath_ReturnsTrueForCloudAndMergedPaths(string path)
    {
        Assert.True(LocalDuplicateQuarantineHelper.IsRemoteOrMergedPath(path));
    }

    [Theory]
    [InlineData("/data/local/tv")]
    [InlineData("/data/animekai/tv")]
    [InlineData("/tmp/local-test")]
    public void IsRemoteOrMergedPath_ReturnsFalseForLocalPaths(string path)
    {
        Assert.False(LocalDuplicateQuarantineHelper.IsRemoteOrMergedPath(path));
    }

    [Fact]
    public void MoveToQuarantine_AbortsWhenRemoteRootOrInsufficientDiskSpace()
    {
        var src = Path.Combine(_tempDir, "dup.mkv");
        File.WriteAllText(src, "dummy");
        var quarantine = Path.Combine(_tempDir, "quarantine");

        Assert.False(LocalDuplicateQuarantineHelper.MoveToQuarantine(
            src,
            "/data/merged/tv",
            quarantine,
            NullLogger.Instance));
        Assert.True(File.Exists(src));

        Assert.False(LocalDuplicateQuarantineHelper.MoveToQuarantine(
            src,
            _tempDir,
            quarantine,
            NullLogger.Instance,
            minFreeBytes: long.MaxValue));
        Assert.True(File.Exists(src));
    }

    [Fact]
    public void HasSufficientFreeDiskSpace_RespectsThreshold()
    {
        Assert.True(LocalDuplicateQuarantineHelper.HasSufficientFreeDiskSpace(_tempDir, minFreeBytes: 1));
        Assert.False(LocalDuplicateQuarantineHelper.HasSufficientFreeDiskSpace(_tempDir, minFreeBytes: long.MaxValue));
    }
}
