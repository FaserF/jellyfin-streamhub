using System;
using System.Web;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Dexter;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class DexterSourceTests
{
    [Fact]
    public void ParseFolderUrl_AcceptsHttps111477AndRejectsHttpOrUntrustedHost()
    {
        var valid = DexterSource.ParseFolderUrl("""{"source":"a.111477.xyz","folder":"https://a.111477.xyz/movies/The%20Shawshank%20Redemption%20%281994%29/"}""");
        Assert.NotNull(valid);
        Assert.Equal("https://a.111477.xyz/movies/The%20Shawshank%20Redemption%20%281994%29/", valid!.AbsoluteUri);

        Assert.Null(DexterSource.ParseFolderUrl("""{"folder":"http://a.111477.xyz/movies/Test/"}"""));
        Assert.Null(DexterSource.ParseFolderUrl("""{"folder":"https://evil.example.com/movies/Test/"}"""));
        Assert.Null(DexterSource.ParseFolderUrl("not-json"));
    }

    [Fact]
    public void ParseDirectoryIndex_RanksQualitiesRespectsCapAndAttachesSubtitles()
    {
        var folder = new Uri("https://a.111477.xyz/movies/Test/");
        const string html = """
            <html><body>
              <a href="../">../</a>
              <a href="/movies/Test/Movie.2160p.x265.mkv">Movie.2160p.x265.mkv</a>
              <a href="/movies/Test/Movie.1080p.x264.mkv">Movie.1080p.x264.mkv</a>
              <a href="/movies/Test/Movie.1080p.REMUX.mkv">Movie.1080p.REMUX.mkv</a>
              <a href="/movies/Test/Movie.en.srt">Movie.en.srt</a>
            </body></html>
            """;

        var capped = DexterSource.ParseDirectoryIndex(folder, html, maxHeight: 1080, preferH264: true);
        Assert.Equal(3, capped.Count);
        Assert.EndsWith("Movie.1080p.x264.mkv", capped[0].Url.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("1080p H.264", capped[0].Quality);
        Assert.Single(capped[0].Subtitles!);
        Assert.Equal("eng", capped[0].Subtitles![0].Language);
    }

    [Fact]
    public void ParseHomepageRecommendations_ExtractsMoviesAndShowsFromJsonLd()
    {
        const string html = """
            <script type="application/ld+json">
            {"@context":"https://schema.org","@type":"ItemList","itemListElement":[
              {"@type":"ListItem","position":1,"url":"https://dexter.pw/show/1405-dexter","name":"Dexter"},
              {"@type":"ListItem","position":2,"url":"https://dexter.pw/movie/278-the-shawshank-redemption","name":"The Shawshank Redemption"}
            ]}
            </script>
            """;

        var items = DexterSource.ParseHomepageRecommendations(html);
        Assert.Equal(2, items.Count);
        Assert.Equal((1405, FilmKind.Tv, "Dexter"), (items[0].TmdbId, items[0].Kind, items[0].Title));
        Assert.Equal((278, FilmKind.Movie, "The Shawshank Redemption"), (items[1].TmdbId, items[1].Kind, items[1].Title));
    }

    [Fact]
    public void ParseSubscribedItems_ParsesTypedAndUntypedEntries()
    {
        var parsed = DexterSyncService.ParseSubscribedItems("movie:278, tv:1405, Oppenheimer");
        Assert.Equal(3, parsed.Count);
        Assert.Equal((FilmKind.Movie, 278), (parsed[0].Kind, parsed[0].TmdbId));
        Assert.Equal((FilmKind.Tv, 1405), (parsed[1].Kind, parsed[1].TmdbId));
        Assert.Null(parsed[2].TmdbId);
        Assert.Equal("Oppenheimer", parsed[2].Raw);
    }

    [Fact]
    public void BuildSignedDirectFilmUrl_ProducesValidSignatureForDexter()
    {
        var config = new PluginConfiguration
        {
            PublicServerUrl = "https://stream.example.com",
            StreamSigningSecret = "REDACTED_SECRET_37858"
        };

        var url = DexterSyncService.BuildSignedDirectFilmUrl(config, FilmKind.Tv, 1405, 1, 2);
        var query = HttpUtility.ParseQueryString(new Uri(url).Query);

        Assert.Equal("dexter", query["provider"]);
        Assert.Equal("1405", query["tmdbId"]);
        Assert.Equal("0", query["exp"]);
        Assert.False(string.IsNullOrWhiteSpace(query["sig"]));
        Assert.True(MovieTvController.VerifySignature(config, "direct-film", "1:2", "1405", 0, query["sig"]!));

        var exp = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
        var sig = MovieTvController.CreateSignature(config, "direct-film", "1:2", "1405", exp);
        Assert.True(MovieTvController.VerifySignature(config, "direct-film", "1:2", "1405", exp, sig));
    }

    [Fact]
    public void VpnRoutingService_MarksDexterHostsAsUncertain()
    {
        var config = new PluginConfiguration
        {
            EnableVpn = true,
            VpnMode = "Always",
            VpnRouteScope = "UncertainOnly",
            VpnProxyUrl = "http://127.0.0.1:8888"
        };

        Assert.True(VpnRoutingService.IsLegallyUncertain(config, "dexter", "https://dexter.pw/api/downloads/movie/278"));
        Assert.True(VpnRoutingService.IsLegallyUncertain(config, "dexter", "https://a.111477.xyz/movies/Test/"));
    }

    [Fact]
    public async Task DexterLibraryService_IntegrateIntoMainLibraries_RemovesDedicatedAndAttachesToPrimary()
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dexter_lib_" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(temp);
        try
        {
            var libMgr = new Moq.Mock<MediaBrowser.Controller.Library.ILibraryManager>();
            var folders = new System.Collections.Generic.List<MediaBrowser.Model.Entities.VirtualFolderInfo>
            {
                new() { Name = "Dexter", Locations = new[] { System.IO.Path.Combine(temp, "movies") } },
                new() { Name = "Filme", CollectionType = MediaBrowser.Model.Entities.CollectionTypeOptions.movies, Locations = new[] { "/data/movies" } },
                new() { Name = "Serien", CollectionType = MediaBrowser.Model.Entities.CollectionTypeOptions.tvshows, Locations = new[] { "/data/tv" } }
            };
            libMgr.Setup(m => m.GetVirtualFolders()).Returns(folders);
            libMgr.Setup(m => m.RemoveVirtualFolder("Dexter", false)).Returns(System.Threading.Tasks.Task.CompletedTask);

            var svc = new DexterLibraryService(libMgr.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<DexterLibraryService>.Instance);
            var cfg = new Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration.StreamingConfiguration
            {
                DexterStoragePath = temp,
                DexterLibraryName = "Dexter",
                DexterIntegrateIntoMainLibraries = true
            };

            var (moviesRoot, tvRoot) = await svc.EnsureDedicatedLibraryAsync(cfg, System.Threading.CancellationToken.None);

            libMgr.Verify(m => m.RemoveVirtualFolder("Dexter", false), Moq.Times.Once);
            libMgr.Verify(m => m.AddVirtualFolder(Moq.It.IsAny<string>(), Moq.It.IsAny<MediaBrowser.Model.Entities.CollectionTypeOptions?>(), Moq.It.IsAny<MediaBrowser.Model.Configuration.LibraryOptions>(), Moq.It.IsAny<bool>()), Moq.Times.Never);
            libMgr.Verify(m => m.AddMediaPath("Filme", Moq.It.Is<MediaBrowser.Model.Configuration.MediaPathInfo>(p => p.Path == moviesRoot)), Moq.Times.Once);
            libMgr.Verify(m => m.AddMediaPath("Serien", Moq.It.Is<MediaBrowser.Model.Configuration.MediaPathInfo>(p => p.Path == tvRoot)), Moq.Times.Once);
        }
        finally
        {
            System.IO.Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void HasEmbyFederationMatch_DetectsTmdbIdAndNormalizedTitle()
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "emby_match_" + System.Guid.NewGuid().ToString("N"));
        var movieDir = System.IO.Path.Combine(temp, "silo", "movies", "Proxies (2026) [tmdbid-1623160] [EmbyMovie-movie-tmdb-1623160]");
        var tvDir = System.IO.Path.Combine(temp, "silo", "tv", "Lupin (2021) [tvdbid-375921] [EmbySeries-series-tvdb-375921]");
        var localizedTvDir = System.IO.Path.Combine(temp, "primary-emby", "tv", "Dexter - Wiedererwachen (2025) [tvdbid-452595] [EmbySeries-3437385]");
        System.IO.Directory.CreateDirectory(movieDir);
        System.IO.Directory.CreateDirectory(tvDir);
        System.IO.Directory.CreateDirectory(localizedTvDir);
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(localizedTvDir, "tvshow.nfo"),
            "<tvshow><title>Dexter: Wiedererwachen</title><originaltitle>Dexter: Resurrection</originaltitle><tmdbid>259909</tmdbid></tvshow>",
            System.Text.Encoding.UTF8);
        try
        {
            Assert.True(DexterSyncService.HasEmbyFederationMatch("movies", 1623160, "Different Title", temp));
            Assert.True(DexterSyncService.HasEmbyFederationMatch("movies", 999999, "Proxies", temp));
            Assert.False(DexterSyncService.HasEmbyFederationMatch("movies", 999999, "Unrelated Film", temp));
            Assert.True(DexterSyncService.HasEmbyFederationMatch("tv", 96677, "Lupin", temp));
            Assert.True(DexterSyncService.HasEmbyFederationMatch("tv", 259909, "Unrelated", temp));
            Assert.True(DexterSyncService.HasEmbyFederationMatch("tv", 999999, "Dexter: Resurrection", temp));
            Assert.False(DexterSyncService.HasEmbyFederationMatch("tv", 12345, "Not Present", temp));
        }
        finally
        {
            System.IO.Directory.Delete(temp, recursive: true);
        }
    }
}
