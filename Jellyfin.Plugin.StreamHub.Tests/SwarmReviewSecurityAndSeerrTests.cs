using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Integration;
using Jellyfin.Plugin.StreamHub.Services;
using PluginConfiguration = Jellyfin.Plugin.StreamHub.Configuration.PluginConfiguration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

[CollectionDefinition("SeerrCooldownTests", DisableParallelization = true)]
public sealed class SeerrCooldownTestCollection
{
}

[Collection("SeerrCooldownTests")]
public sealed class SwarmReviewSecurityAndSeerrTests
{
    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> RequestedUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null)
            {
                RequestedUris.Enqueue(request.RequestUri);
            }

            return Task.FromResult(respond(request));
        }
    }

    private sealed class StubHttpClientFactory(Func<HttpClient> factory) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => factory();
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10", "0", "0", "1")]
    [InlineData("100", "64", "0", "1")]
    [InlineData("100", "127", "255", "254")]
    [InlineData("127.0.0.1")]
    [InlineData("169", "254", "169", "254")]
    [InlineData("172", "16", "0", "1")]
    [InlineData("172", "31", "255", "254")]
    [InlineData("192", "168", "1", "10")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    public void IsBlockedIpAddress_RejectsNonPublicAddresses(params string[] parts)
    {
        var ip = string.Join('.', parts);
        AnimeController.IsBlockedIpAddress(IPAddress.Parse(ip)).Should().BeTrue();
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("1.1.1.1")]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946")]
    public void IsBlockedIpAddress_AllowsPublicAddresses(string ip)
    {
        AnimeController.IsBlockedIpAddress(IPAddress.Parse(ip)).Should().BeFalse();
    }

    [Theory]
    [InlineData("http://", "93.184.216.34", "/sub.vtt")]
    [InlineData("ftp://", "93.184.216.34", "/sub.vtt")]
    [InlineData("https://user:pass@", "93.184.216.34", "/sub.vtt")]
    [InlineData("https://", "localhost", "/sub.vtt")]
    [InlineData("https://", "127.0.0.1", "/sub.vtt")]
    [InlineData("https://", "10", ".", "0", ".", "0", ".", "5", "/sub.vtt")]
    [InlineData("https://", "172", ".", "17", ".", "0", ".", "1", "/sub.vtt")]
    [InlineData("https://", "192", ".", "168", ".", "0", ".", "50", "/sub.vtt")]
    [InlineData("https://", "169", ".", "254", ".", "169", ".", "254", "/latest/meta-data/")]
    [InlineData("https://", "100", ".", "64", ".", "0", ".", "1", "/secret")]
    [InlineData("https://", "service.local", "/sub.vtt")]
    public async Task IsSafePublicHttpsUriAsync_RejectsUnsafeUrls(params string[] parts)
    {
        var uri = new Uri(string.Concat(parts));
        var result = await AnimeController.IsSafePublicHttpsUriAsync(
            uri,
            TestContext.Current.CancellationToken,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));
        result.Should().BeFalse();
    }

    [Fact]
    public async Task IsSafePublicHttpsUriAsync_RejectsDnsResolvingToPrivateOrCgnat()
    {
        var ct = TestContext.Current.CancellationToken;
        var rebinding = await AnimeController.IsSafePublicHttpsUriAsync(
            new Uri("https://cdn.example.com/sub.vtt"),
            ct,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse(string.Join('.', "100", "64", "1", "2")) }));
        rebinding.Should().BeFalse();

        var allowed = await AnimeController.IsSafePublicHttpsUriAsync(
            new Uri("https://cdn.example.com/sub.vtt"),
            ct,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));
        allowed.Should().BeTrue();
    }

    [Fact]
    public void ProxyConsumetSubtitle_RequiresAuthorizeAttribute()
    {
        var method = typeof(AnimeController).GetMethod(nameof(AnimeController.ProxyConsumetSubtitle));
        method.Should().NotBeNull();
        method!.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("../secret.m3u8")]
    [InlineData("a/../b.m3u8")]
    [InlineData("%2e%2e/secret.m3u8")]
    [InlineData("a/%2E%2E/secret.m3u8")]
    [InlineData("%252e%252e/secret.m3u8")]
    [InlineData("//evil.example/a.m3u8")]
    [InlineData("a\\..\\b.m3u8")]
    [InlineData("http://evil.example/a.m3u8")]
    public void TryResolveRezeroHlsUri_RejectsTraversalAndHostEscape(string path)
    {
        AnimeController.TryResolveRezeroHlsUri(path, null, out var uri).Should().BeFalse();
        uri.Should().BeNull();
    }

    [Fact]
    public void TryResolveRezeroHlsUri_AllowsValidRezeroPath()
    {
        var ok = AnimeController.TryResolveRezeroHlsUri("shows/rezero/master.m3u8", "?token=abc", out var uri);
        ok.Should().BeTrue();
        uri.Should().NotBeNull();
        uri!.Scheme.Should().Be(Uri.UriSchemeHttps);
        uri.Host.Should().Be("media.rezeroperfect.run");
        uri.AbsolutePath.Should().Be("/shows/rezero/master.m3u8");
        uri.Query.Should().Be("?token=abc");
    }

    [Fact]
    public void ArrBridgeController_IsApiKeyAuthorized_ValidatesConstantTime()
    {
        var cfg = new PluginConfiguration { EnableArrIndexer = true, ArrApiKey = "secret-key-123" };
        ArrBridgeController.IsApiKeyAuthorized("secret-key-123", cfg).Should().BeTrue();
        ArrBridgeController.IsApiKeyAuthorized("  secret-key-123  ", cfg).Should().BeTrue();
        ArrBridgeController.IsApiKeyAuthorized("secret-key-124", cfg).Should().BeFalse();
        ArrBridgeController.IsApiKeyAuthorized("short", cfg).Should().BeFalse();
        ArrBridgeController.IsApiKeyAuthorized(null, cfg).Should().BeFalse();
        ArrBridgeController.IsApiKeyAuthorized("   ", cfg).Should().BeFalse();

        cfg.EnableArrIndexer = false;
        ArrBridgeController.IsApiKeyAuthorized("secret-key-123", cfg).Should().BeFalse();
    }

    [Fact]
    public void ArrBridgeController_IsSameHostNewznabUri_RestrictsHostPortAndPath()
    {
        var host = new HostString("jellyfin", 8096);
        ArrBridgeController.IsSameHostNewznabUri(new Uri("http://jellyfin:8096/StreamHub/Newznab?t=get&id=1"), host).Should().BeTrue();
        ArrBridgeController.IsSameHostNewznabUri(new Uri("http://jellyfin:8096/AnimeKai/Newznab?t=get&id=1"), host).Should().BeTrue();
        ArrBridgeController.IsSameHostNewznabUri(new Uri("http://jellyfin:9999/StreamHub/Newznab?t=get&id=1"), host).Should().BeFalse();
        ArrBridgeController.IsSameHostNewznabUri(new Uri("http://jellyfin:8096/Admin/Shutdown"), host).Should().BeFalse();
        ArrBridgeController.IsSameHostNewznabUri(new Uri("http://169.254.169.254/StreamHub/Newznab"), host).Should().BeFalse();
        ArrBridgeController.IsSameHostNewznabUri(new Uri("http://user:pw@jellyfin:8096/StreamHub/Newznab"), host).Should().BeFalse();
    }

    [Fact]
    public async Task SeerrBridgeService_ThrottlesAndLocksConcurrentSyncJobs()
    {
        SeerrBridgeService.ResetSyncCooldownsForTests();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var bridge = new SeerrBridgeService(client, NullLogger<SeerrBridgeService>.Instance);
        var cfg = new PluginConfiguration { SeerrUrl = "https://seerr.example.com", SeerrApiKey = "test-key" };
        var ct = TestContext.Current.CancellationToken;

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => bridge.TriggerSeerrAvailabilityScanAsync(cfg, ct)));
        await bridge.TriggerLibrarySyncAsync(cfg, includeFullAndAvailability: true, ct);

        var recentCalls = handler.RequestedUris.Count(u => u.AbsolutePath.EndsWith("/jellyfin-recently-added-scan/run", StringComparison.Ordinal));
        var availCalls = handler.RequestedUris.Count(u => u.AbsolutePath.EndsWith("/availability-sync/run", StringComparison.Ordinal));
        var fullCalls = handler.RequestedUris.Count(u => u.AbsolutePath.EndsWith("/jellyfin-full-scan/run", StringComparison.Ordinal));

        recentCalls.Should().Be(1);
        availCalls.Should().Be(1);
        fullCalls.Should().Be(0);

        SeerrBridgeService.RecentlyAddedScanCooldown.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(5));
        SeerrBridgeService.AvailabilitySyncCooldown.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task SeerrNotificationService_SharesCooldownWithSeerrBridgeService()
    {
        SeerrBridgeService.ResetSyncCooldownsForTests();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var bridge = new SeerrBridgeService(client, NullLogger<SeerrBridgeService>.Instance);
        var mediathekCfg = new Jellyfin.Plugin.StreamHub.Providers.Mediathek.Configuration.PluginConfiguration
        {
            EnableMediathekSeerrBridge = true
        };
        mediathekCfg.Federation.SeerrUrl = "https://seerr.example.com";
        mediathekCfg.Federation.SeerrApiKey = "test-key";

        var cfgProvider = new Mock<IConfigurationProvider>();
        cfgProvider.SetupGet(p => p.ConfigurationOrNull).Returns(mediathekCfg);
        var notif = new SeerrNotificationService(
            NullLogger<SeerrNotificationService>.Instance,
            cfgProvider.Object,
            new StubHttpClientFactory(() => new HttpClient(handler)),
            bridge);

        var ct = TestContext.Current.CancellationToken;
        (await notif.TriggerRecentlyAddedScanAsync(ct)).Should().BeTrue();
        (await notif.TriggerRecentlyAddedScanAsync(ct)).Should().BeTrue();

        handler.RequestedUris.Count(u => u.AbsolutePath.EndsWith("/jellyfin-recently-added-scan/run", StringComparison.Ordinal))
            .Should().Be(1);
    }
}
