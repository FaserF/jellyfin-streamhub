using System;
using System.IO;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class MkvCacheResilienceTests
{
    [Theory]
    [InlineData(1, "Server returned 403 Forbidden", true, true)]
    [InlineData(1, "Server returned 404 Not Found", true, true)]
    [InlineData(1, "Server returned 429 Too Many Requests", true, true)]
    [InlineData(1, "Server returned 502 Bad Gateway", true, true)]
    [InlineData(1, "Connection timed out", true, true)]
    [InlineData(1, "Operation timed out", true, true)]
    [InlineData(1, "http://example/sub.vtt: Invalid data found when processing input", true, true)]
    [InlineData(0, "Server returned 403 Forbidden", true, false)]
    [InlineData(1, "Server returned 403 Forbidden", false, false)]
    public void ShouldRetryWithoutSubtitles_HandlesHttpTimeoutsAndInvalidData(int exitCode, string stderr, bool hasSubs, bool expected)
    {
        Assert.Equal(expected, MkvRemuxHelper.ShouldRetryWithoutSubtitles(exitCode, stderr, hasSubs));
    }

    [Fact]
    public void PruneCache_ProtectsActiveAndRecentPartFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mkv_prune_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var activePart = Path.Combine(dir, "active.mkv.part");
        var recentPart = Path.Combine(dir, "recent.mkv.part");
        var stalePart = Path.Combine(dir, "stale.mkv.part");
        try
        {
            File.WriteAllText(activePart, "active");
            File.WriteAllText(recentPart, "recent");
            File.WriteAllText(stalePart, "stale");

            File.SetLastWriteTimeUtc(activePart, DateTime.UtcNow.AddMinutes(-30));
            File.SetLastWriteTimeUtc(recentPart, DateTime.UtcNow.AddMinutes(-5));
            File.SetLastWriteTimeUtc(stalePart, DateTime.UtcNow.AddMinutes(-30));

            MkvDualAudioHelper.RegisterActivePart(activePart);
            MkvDualAudioHelper.PruneCache(dir, maxFiles: 8, maxBytes: 6L * 1024 * 1024 * 1024);

            Assert.True(File.Exists(activePart), "Active .part must never be pruned");
            Assert.True(File.Exists(recentPart), "Recent .part (< 15 min) must be kept");
            Assert.False(File.Exists(stalePart), "Inactive stale .part (> 15 min) should be pruned");
        }
        finally
        {
            MkvDualAudioHelper.UnregisterActivePart(activePart);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConcurrencyAndCacheDefaults_AllowParallelRemuxAndBoundedCache()
    {
        Assert.True(MkvDualAudioHelper.DefaultMaxCacheFiles >= 8);
        Assert.Equal(4L * 1024 * 1024 * 1024, MkvDualAudioHelper.DefaultMaxCacheBytes);
        Assert.True(MkvDualAudioHelper.GlobalActiveRemuxGate.CurrentCount >= 3);
    }

    [Fact]
    public void ResolveMaxCacheBytes_HonorsValidEnvOverrideAndIgnoresInvalid()
    {
        var orig = Environment.GetEnvironmentVariable("STREAMHUB_CACHE_MAX_BYTES");
        try
        {
            Environment.SetEnvironmentVariable("STREAMHUB_CACHE_MAX_BYTES", null);
            Assert.Equal(MkvDualAudioHelper.DefaultMaxCacheBytes, MkvDualAudioHelper.ResolveMaxCacheBytes());

            Environment.SetEnvironmentVariable("STREAMHUB_CACHE_MAX_BYTES", "1024");
            Assert.Equal(MkvDualAudioHelper.DefaultMaxCacheBytes, MkvDualAudioHelper.ResolveMaxCacheBytes());

            var custom = (3L * 1024 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Environment.SetEnvironmentVariable("STREAMHUB_CACHE_MAX_BYTES", custom);
            Assert.Equal(3L * 1024 * 1024 * 1024, MkvDualAudioHelper.ResolveMaxCacheBytes());
        }
        finally
        {
            Environment.SetEnvironmentVariable("STREAMHUB_CACHE_MAX_BYTES", orig);
        }
    }

    [Fact]
    public void HasMatroskaEbmlHeader_ValidatesMagicBytes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mkv_ebml_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var validPath = Path.Combine(dir, "valid.mkv");
        var invalidPath = Path.Combine(dir, "invalid.mkv");
        try
        {
            File.WriteAllBytes(validPath, new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x01, 0x02 });
            File.WriteAllBytes(invalidPath, new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74 });

            Assert.True(MkvDualAudioHelper.HasMatroskaEbmlHeader(validPath));
            Assert.False(MkvDualAudioHelper.HasMatroskaEbmlHeader(invalidPath));
            Assert.False(MkvDualAudioHelper.HasMatroskaEbmlHeader(Path.Combine(dir, "missing.mkv")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ForegroundRemuxCounter_TracksActiveCountSafely()
    {
        var baseline = MkvDualAudioHelper.ActiveForegroundRemuxCount;
        MkvDualAudioHelper.EnterForegroundRemux();
        try
        {
            Assert.Equal(baseline + 1, MkvDualAudioHelper.ActiveForegroundRemuxCount);
        }
        finally
        {
            MkvDualAudioHelper.ExitForegroundRemux();
        }

        Assert.Equal(baseline, MkvDualAudioHelper.ActiveForegroundRemuxCount);
    }
}
