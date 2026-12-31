using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class NewznabAndSabnzbdTests
{
    [Fact]
    public void BuildCapsXml_ReturnsValidNewznabCapabilities()
    {
        var svc = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);
        var xml = svc.BuildCapsXml();
        var doc = XDocument.Parse(xml);

        Assert.Equal("caps", doc.Root?.Name.LocalName);
        Assert.Contains(doc.Descendants("subcat"), c => c.Attribute("id")?.Value == "5070");
        Assert.Contains(doc.Descendants("tv-search"), t => t.Attribute("available")?.Value == "yes");
    }

    [Fact]
    public void BuildSyntheticNzb_RoundTripsPayloadToken()
    {
        var svc = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);
        var token = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
            "consumet",
            "hianime",
            "mushoku-tensei-452",
            "Mushoku Tensei",
            "8708",
            1,
            7,
            "94664",
            "371310",
            "tt13293588",
            false));

        var nzb = svc.BuildSyntheticNzb(token);
        var doc = XDocument.Parse(nzb);
        var metaToken = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta" && e.Attribute("type")?.Value == "animekai-token")?.Value;
        Assert.Equal(token, metaToken);

        var decoded = NewznabIndexerService.DecodeToken(metaToken);
        Assert.NotNull(decoded);
        Assert.Equal("mushoku-tensei-452", decoded!.ShowSlug);
        Assert.Equal(7, decoded.Episode);
    }

    [Fact]
    public async Task SearchAsync_MockConsumet_ReturnsRssItemsWithNewznabAttributesAndAuthHeader()
    {
        var seenHeaders = new System.Collections.Generic.List<(string Url, string? ApiKey)>();
        var handler = StubHandler.FromRequest(req =>
        {
            var url = req.RequestUri?.ToString() ?? string.Empty;
            var key = req.Headers.TryGetValues(ConsumetProxyAuthHelper.HeaderName, out var vals)
                ? string.Join(",", vals)
                : null;
            seenHeaders.Add((url, key));

            if (url.Contains("/search/"))
            {
                return "{\"results\":[{\"id\":\"fairy-tail-1236\",\"title\":\"Fairy Tail\"}]}";
            }

            if (url.Contains("/info/"))
            {
                return "{\"id\":\"fairy-tail-1236\",\"title\":\"Fairy Tail\",\"episodes\":[{\"id\":\"20563\",\"number\":1,\"title\":\"Episode 1\"}]}";
            }

            return "{}";
        });

        var svc = new NewznabIndexerService(new HttpClient(handler), NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration
        {
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime",
            ConsumetProxyApiKey = "proxy-secret-key"
        };
        var xml = await svc.SearchAsync("tvsearch", "Fairy Tail", "114801", "tt1528406", "46261", 1, 1, "http://jellyfin:8096", "testkey", cfg, CancellationToken.None);
        var doc = XDocument.Parse(xml);

        var items = doc.Descendants("item").ToList();
        Assert.Single(items);
        Assert.Contains("[AnimeKai] Fairy Tail - S01E01", items[0].Element("title")?.Value);
        Assert.Contains("[STRM]", items[0].Element("title")?.Value);
        Assert.Contains(seenHeaders, h => h.Url.Contains("/search/") && h.ApiKey == "proxy-secret-key");
        Assert.Contains(seenHeaders, h => h.Url.Contains("/info/") && h.ApiKey == "proxy-secret-key");
    }

    [Fact]
    public void AnimeDownloadEmulationService_GetSabConfigAndHistory_ReturnsExpectedShape()
    {
        var syncMock = new Mock<IAnimeSyncService>();
        var libMock = new Mock<ILibraryManager>();
        var svc = new AnimeDownloadEmulationService(syncMock.Object, libMock.Object, NullLogger<AnimeDownloadEmulationService>.Instance);

        var sabCfgJson = JsonSerializer.Serialize(svc.GetSabConfig(new PluginConfiguration { DedicatedStoragePath = "/data/animekai" }));
        Assert.Contains("animekai", sabCfgJson);
        Assert.Contains("/data/animekai", sabCfgJson);

        var queueJson = JsonSerializer.Serialize(svc.GetQueue());
        Assert.Contains("slots", queueJson);
    }

    [Fact]
    public async Task SearchAsync_EmptyResults_DoesNotQueuePendingRequest()
    {
        var handler = new StubHandler(_ => "{\"results\":[]}");
        var reqService = new StreamRequestService(
            new Mock<IAnimeSyncService>().Object,
            new SeerrBridgeService(new HttpClient(handler), NullLogger<SeerrBridgeService>.Instance),
            NullLogger<StreamRequestService>.Instance);

        var svc = new NewznabIndexerService(
            new HttpClient(handler),
            NullLogger<NewznabIndexerService>.Instance,
            requestService: reqService);

        var cfg = new PluginConfiguration
        {
            EnableConsumet = true,
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime"
        };

        var xml = await svc.SearchAsync("tvsearch", "Black Clover 120", "331753", null, "73223", 1, 120, "http://jellyfin:8096", "testkey", cfg, CancellationToken.None);
        var doc = XDocument.Parse(xml);

        Assert.Empty(doc.Descendants("item"));
        Assert.Empty(reqService.GetRequests());
    }

    [Fact]
    public async Task SearchAsync_PreMinYearAnime_IsBlockedByPolicyGate()
    {
        var handler = new StubHandler(url =>
        {
            if (url.Contains("api.ani.zip/mappings"))
            {
                return "{\"titles\":{\"en\":\"Ulysses 31\"},\"episodes\":{\"1\":{\"airdate\":\"1981-10-03\"}}}";
            }

            if (url.Contains("/search/"))
            {
                return "{\"results\":[{\"id\":\"ulysses-31-5810\",\"title\":\"Ulysses 31\"}]}";
            }

            if (url.Contains("/info/"))
            {
                return "{\"id\":\"ulysses-31-5810\",\"title\":\"Ulysses 31\",\"episodes\":[{\"id\":\"1\",\"number\":1,\"title\":\"Episode 1\"}]}";
            }

            return "{}";
        });

        var svc = new NewznabIndexerService(new HttpClient(handler), NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration
        {
            EnableConsumet = true,
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime",
            ConsumetMinYear = 2012
        };

        var xml = await svc.SearchAsync("tvsearch", "Ulysses 31", "999999", "tt0131190", null, 1, 1, "http://jellyfin:8096", "testkey", cfg, CancellationToken.None);
        var doc = XDocument.Parse(xml);

        Assert.Empty(doc.Descendants("item"));
    }

    [Fact]
    public async Task SearchAsync_BlankQuery_ReturnsEmptyValidRssWithoutProbeItem()
    {
        var svc = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration
        {
            EnableConsumet = true,
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime"
        };

        var xml = await svc.SearchAsync("tvsearch", null, null, null, null, null, null, "http://jellyfin:8096", "testkey", cfg, CancellationToken.None);
        var doc = XDocument.Parse(xml);

        Assert.Equal("rss", doc.Root?.Name.LocalName);
        Assert.Empty(doc.Descendants("item"));
        var resp = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "response");
        Assert.Equal("0", resp?.Attribute("total")?.Value);
    }

    [Fact]
    public async Task AnimeDownloadEmulationService_RejectsProbePayloadImmediately()
    {
        var syncMock = new Mock<IAnimeSyncService>();
        var libMock = new Mock<ILibraryManager>();
        var svc = new AnimeDownloadEmulationService(syncMock.Object, libMock.Object, NullLogger<AnimeDownloadEmulationService>.Instance);
        var nzbSvc = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);
        var token = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
            "consumet", "hianime", "probe", "AnimeKai Feed Probe", "probe", 1, 1, null, null, null, false));
        var nzbXml = nzbSvc.BuildSyntheticNzb(token);

        var nzoId = svc.EnqueueNzb(nzbXml, "animekai", new PluginConfiguration { DedicatedStoragePath = "/tmp/animekai-probe-test" });

        // Wait briefly for background Task.Run to finish marking job Failed
        string? historyJson = null;
        for (var i = 0; i < 30; i++)
        {
            historyJson = JsonSerializer.Serialize(svc.GetHistory());
            if (historyJson.Contains(nzoId, System.StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.NotNull(historyJson);
        Assert.Contains(nzoId, historyJson);
        Assert.Contains("Failed", historyJson);
        syncMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnimeDownloadEmulationService_FiltersHistoryAndConfigByCategory()
    {
        var syncMock = new Mock<IAnimeSyncService>();
        var libMock = new Mock<ILibraryManager>();
        var svc = new AnimeDownloadEmulationService(syncMock.Object, libMock.Object, NullLogger<AnimeDownloadEmulationService>.Instance);
        var nzbSvc = new NewznabIndexerService(new HttpClient(), NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration { DedicatedStoragePath = "/tmp/streamhub-cat-test" };

        var sabCfgJson = JsonSerializer.Serialize(svc.GetSabConfig(cfg));
        Assert.Contains("streamhub-tv", sabCfgJson);
        Assert.Contains("streamhub-movies", sabCfgJson);
        Assert.Contains("animekai-tv", sabCfgJson);
        Assert.Contains("animekai-movies", sabCfgJson);

        var tvToken = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
            "consumet", "hianime", "probe", "StreamHub TV Probe", "probe", 1, 1, null, null, null, false));
        var movieToken = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
            "consumet", "hianime", "probe", "StreamHub Movie Probe", "probe", 1, 1, null, null, null, false));

        var tvId = svc.EnqueueNzb(nzbSvc.BuildSyntheticNzb(tvToken), "streamhub-tv", cfg);
        var movieId = svc.EnqueueNzb(nzbSvc.BuildSyntheticNzb(movieToken), "streamhub-movies", cfg);

        for (var i = 0; i < 30; i++)
        {
            var allHistory = JsonSerializer.Serialize(svc.GetHistory("*"));
            if (allHistory.Contains(tvId, System.StringComparison.Ordinal) &&
                allHistory.Contains(movieId, System.StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(50);
        }

        var tvHistory = JsonSerializer.Serialize(svc.GetHistory("streamhub-tv"));
        Assert.Contains(tvId, tvHistory);
        Assert.DoesNotContain(movieId, tvHistory);

        var movieHistory = JsonSerializer.Serialize(svc.GetHistory("streamhub-movies"));
        Assert.Contains(movieId, movieHistory);
        Assert.DoesNotContain(tvId, movieHistory);

        var wildcardHistory = JsonSerializer.Serialize(svc.GetHistory(null));
        Assert.Contains(tvId, wildcardHistory);
        Assert.Contains(movieId, wildcardHistory);
    }

    [Fact]
    public async Task SearchAsync_ConsumetFallback_RejectsUnrelatedTitleMatches()
    {
        var handler = new StubHandler(url =>
        {
            if (url.Contains("/search/"))
            {
                return "{\"results\":[{\"id\":\"they-were-11\",\"title\":\"They Were 11\"},{\"id\":\"jmaf23th\",\"title\":\"JMAF23th\"}]}";
            }

            if (url.Contains("/info/"))
            {
                return "{\"id\":\"they-were-11\",\"title\":\"They Were 11\",\"episodes\":[{\"id\":\"1\",\"number\":1,\"title\":\"Ep 1\"}]}";
            }

            return "{}";
        });

        var svc = new NewznabIndexerService(new HttpClient(handler), NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration
        {
            EnableConsumet = true,
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime"
        };

        var xml = await svc.SearchAsync("tvsearch", "KonoSuba", null, null, null, 0, 3, "http://jellyfin:8096", "testkey", cfg, CancellationToken.None);
        var doc = XDocument.Parse(xml);

        Assert.Empty(doc.Descendants("item"));
    }

    [Fact]
    public void RankAndFilterSeasonCandidates_SeasonZero_OnlyMatchesSpecialsOrOvas()
    {
        var items = new[]
        {
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(1, "KonoSuba: God's Blessing on This Wonderful World!", [], 2016, "FINISHED", null, 10, false, []),
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(2, "KonoSuba: God's Blessing on This Wonderful World! Season 3", [], 2024, "FINISHED", null, 11, false, []),
            new Jellyfin.Plugin.StreamHub.Features.Streaming.Anime(3, "KonoSuba: God's Blessing on This Wonderful World! OVA", [], 2016, "FINISHED", null, 1, false, []),
        };

        var result = DirectArrHelper.RankAndFilterSeasonCandidates(items, "KonoSuba", 0);

        Assert.Single(result);
        Assert.Equal(3, result[0].Id);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly System.Func<HttpRequestMessage, string> _responder;
        public StubHandler(System.Func<string, string> responder) => _responder = req => responder(req.RequestUri?.ToString() ?? string.Empty);
        private StubHandler(System.Func<HttpRequestMessage, string> responder) => _responder = responder;
        public static StubHandler FromRequest(System.Func<HttpRequestMessage, string> responder) => new(responder);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = _responder(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public void TryEnqueueNzb_RejectsPlainNonStreamHubNzb()
    {
        var svc = new AnimeDownloadEmulationService(new Mock<IAnimeSyncService>().Object, new Mock<ILibraryManager>().Object, NullLogger<AnimeDownloadEmulationService>.Instance);
        const string plainNzb = "<nzb><file subject=\"Real.Usenet.Release.S01E01\"><segments><segment bytes=\"1\" number=\"1\">abc</segment></segments></file></nzb>";
        Assert.Null(svc.TryEnqueueNzb(plainNzb, "tv", new PluginConfiguration()));
    }
}
