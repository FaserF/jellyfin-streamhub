using System.Net.Http;
using System.IO;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class ConsumetAuthAndHygieneTests
{
    [Fact]
    public void ApplyProxyApiKey_SetsXProxyApiKeyHeader()
    {
        using var req = ConsumetProxyAuthHelper.CreateAuthenticatedGet("http://consumet-proxy:3000/health", "test-secret-key");
        Assert.True(req.Headers.TryGetValues(ConsumetProxyAuthHelper.HeaderName, out var values));
        Assert.Equal("test-secret-key", Assert.Single(values));
        Assert.False(req.Headers.Contains("X-Api-Key"));
    }

    [Fact]
    public void DeleteDirectoryIfNoRealVideo_RefusesToDeleteDirectoryWithStrmFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"streamhub-test-{Guid.NewGuid():N}");
        var seasonDir = Path.Combine(tempRoot, "Season 01");
        Directory.CreateDirectory(seasonDir);
        var strmFile = Path.Combine(seasonDir, "Golden Time - S01E01.strm");
        File.WriteAllText(strmFile, "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/1.mkv");
        try
        {
            var deleted = CanonicalTvRootHelper.DeleteDirectoryIfNoRealVideo(tempRoot);
            Assert.False(deleted);
            Assert.True(File.Exists(strmFile));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void DeleteDirectoryIfNoRealVideo_DeletesDirectoryWithOnlyTrailerAndMetadata()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"streamhub-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        File.WriteAllText(Path.Combine(tempRoot, "trailer.strm"), "http://127.0.0.1:8096/trailer");
        File.WriteAllText(Path.Combine(tempRoot, "tvshow.nfo"), "<tvshow />");
        try
        {
            var deleted = CanonicalTvRootHelper.DeleteDirectoryIfNoRealVideo(tempRoot);
            Assert.True(deleted);
            Assert.False(Directory.Exists(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void RemoveOrphanEpisodeSidecars_DoesNotThrowOnMissingOrReadOnlyRoot()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"streamhub-test-{Guid.NewGuid():N}");
        var seasonDir = Path.Combine(tempRoot, "ShowA", "Season 01");
        Directory.CreateDirectory(seasonDir);
        var orphanNfo = Path.Combine(seasonDir, "ShowA - S01E99.nfo");
        File.WriteAllText(orphanNfo, "<episodedetails />");
        try
        {
            var removed = ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(new[] { tempRoot }, NullLogger.Instance);
            Assert.Equal(1, removed);
            Assert.False(File.Exists(orphanNfo));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
