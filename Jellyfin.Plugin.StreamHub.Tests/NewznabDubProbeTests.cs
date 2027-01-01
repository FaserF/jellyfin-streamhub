using System.Net;
using System.Text;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class NewznabDubProbeTests
{
    private sealed class CountingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public int CallCount { get; private set; }
        public string? LastUrl { get; private set; }
        public string? LastApiKey { get; private set; }

        public CountingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastUrl = request.RequestUri?.ToString();
            LastApiKey = request.Headers.TryGetValues("X-Proxy-Api-Key", out var vals) ? vals.FirstOrDefault() : null;
            return Task.FromResult(_responder(request));
        }
    }

    [Fact]
    public async Task HasVerifiedDubOrProbeAsync_ProbesWithAuthHeaderAndCachesPositiveResult()
    {
        var handler = new CountingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"sources":[{"url":"https://cdn.example/master.m3u8","quality":"auto"}]}""", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);
        var svc = new NewznabIndexerService(http, NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration
        {
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime",
            ConsumetProxyApiKey = "secret-key-123"
        };
        var info = new ConsumetAnimeInfo
        {
            Id = $"probe-pos-{Guid.NewGuid():N}",
            Episodes = new List<ConsumetEpisode> { new() { Id = "ep-50396", Number = 1 } }
        };

        var first = await svc.HasVerifiedDubOrProbeAsync(info, cfg, TestContext.Current.CancellationToken);
        var second = await svc.HasVerifiedDubOrProbeAsync(info, cfg, TestContext.Current.CancellationToken);

        Assert.True(first);
        Assert.True(second);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal("http://consumet-proxy:3000/anime/hianime/watch/ep-50396?category=dub", handler.LastUrl);
        Assert.Equal("secret-key-123", handler.LastApiKey);
        Assert.Contains("[English][Dual-Audio][Multi-Sub]", NewznabIndexerService.BuildConsumetReleaseTitle("Chained Soldier", 1, 1, false, "2024", first));
    }

    [Fact]
    public async Task HasVerifiedDubOrProbeAsync_EmptySourcesReturnsFalseAndCaches()
    {
        var handler = new CountingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"sources":[]}""", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);
        var svc = new NewznabIndexerService(http, NullLogger<NewznabIndexerService>.Instance);
        var cfg = new PluginConfiguration
        {
            ConsumetApiUrl = "http://consumet-proxy:3000",
            ConsumetProvider = "hianime",
            ConsumetProxyApiKey = "secret-key-123"
        };
        var info = new ConsumetAnimeInfo
        {
            Id = $"probe-neg-{Guid.NewGuid():N}",
            Episodes = new List<ConsumetEpisode> { new() { Id = "ep-nodub", Number = 1 } }
        };

        var first = await svc.HasVerifiedDubOrProbeAsync(info, cfg, TestContext.Current.CancellationToken);
        var second = await svc.HasVerifiedDubOrProbeAsync(info, cfg, TestContext.Current.CancellationToken);

        Assert.False(first);
        Assert.False(second);
        Assert.Equal(1, handler.CallCount);
        Assert.Contains("[Japanese][Multi-Sub]", NewznabIndexerService.BuildConsumetReleaseTitle("Sub Only Show", 1, 1, false, "2024", first));
    }
}
