using System;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class SafeHttpVpnTests
{
    [Fact]
    public void Validate_RejectsNonHttpsForExternalStreamingSites()
    {
        Assert.Throws<ProviderException>(() =>
            SafeHttp.Validate(new Uri("http://zokoanime.video/watch/1"), media: false));
        Assert.Throws<ProviderException>(() =>
            SafeHttp.Validate(new Uri("http://animegg.org/series/test"), media: false));

        // HTTPS succeeds
        SafeHttp.Validate(new Uri("https://zokoanime.video/watch/1"), media: false);
    }

    [Fact]
    public void ShouldUseVpnProxy_RoutesUncertainSitesThroughProxyAndSupportsDynamic403Fallback()
    {
        SafeHttp.ClearDynamicVpnHostsForTest();
        var config = new PluginConfiguration
        {
            EnableVpn = true,
            VpnMode = "Proxy",
            VpnProxyUrl = "http://vpn-proxy.internal:8888",
            VpnRouteScope = "UncertainOnly"
        };

        Assert.True(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://zokoanime.video/api")));
        Assert.True(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://animegg.org/")));
        Assert.True(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://flixhqz.net/movie")));
        Assert.False(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://graphql.anilist.co")));
        Assert.False(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://api.themoviedb.org/3/movie/1")));

        // Dynamic 403/429 fallback marks host to use VPN temporarily without hardcoding hostnames.
        SafeHttp.MarkHostRequiresVpn("graphql.anilist.co", TimeSpan.FromMinutes(5));
        Assert.True(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://graphql.anilist.co")));

        // Expired entry falls back to direct.
        SafeHttp.MarkHostRequiresVpn("expired.example.test", TimeSpan.FromMilliseconds(-1));
        Assert.False(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://expired.example.test")));
        SafeHttp.ClearDynamicVpnHostsForTest();
    }

    [Fact]
    public void VpnRoutingService_KeepsLocalAndPrivateHostsDirectWithoutHardcodedMetadataLists()
    {
        var config = new PluginConfiguration
        {
            EnableVpn = true,
            VpnMode = "HttpProxy",
            VpnProxyUrl = "http://vpn-proxy.internal:8888",
            VpnRouteScope = "UncertainOnly"
        };

        Assert.False(Jellyfin.Plugin.StreamHub.Services.VpnRoutingService.IsLegallyUncertain(config, "hianime", "http://consumet-proxy:3000/test"));
        Assert.False(Jellyfin.Plugin.StreamHub.Services.VpnRoutingService.IsLegallyUncertain(config, "hianime", "http://127.0.0.1:8096/test"));
        Assert.False(Jellyfin.Plugin.StreamHub.Services.VpnRoutingService.IsLegallyUncertain(config, "hianime", "http://service.local/test"));
        Assert.True(Jellyfin.Plugin.StreamHub.Services.VpnRoutingService.IsLegallyUncertain(config, "hianime", "https://example.org/video"));
    }

    [Fact]
    public void PermanentDirectStreamSignature_IsDeterministicAndVerified()
    {
        var config = new PluginConfiguration { StreamSigningSecret = "unit-test-signing-secret" }; // gitleaks:allow
        var sig1 = Jellyfin.Plugin.StreamHub.Controllers.MovieTvController.CreatePermanentSignature(config, "direct-film", "movie", "801688");
        var sig2 = Jellyfin.Plugin.StreamHub.Controllers.MovieTvController.CreatePermanentSignature(config, "direct-film", "movie", "801688");

        Assert.Equal(sig1, sig2);
        Assert.True(Jellyfin.Plugin.StreamHub.Controllers.MovieTvController.VerifySignature(config, "direct-film", "movie", "801688", 0, sig1));
        Assert.False(Jellyfin.Plugin.StreamHub.Controllers.MovieTvController.VerifySignature(config, "direct-film", "movie", "801689", 0, sig1));
        Assert.False(Jellyfin.Plugin.StreamHub.Controllers.MovieTvController.VerifySignature(config, "direct-film", "movie", "801688", 0, "deadbeef"));
    }

    [Fact]
    public void ShouldUseVpnProxy_DisabledWhenVpnOff()
    {
        var config = new PluginConfiguration
        {
            EnableVpn = false,
            VpnMode = "Off",
            VpnProxyUrl = "http://privado-vpn-media:8888"
        };

        Assert.False(SafeHttp.ShouldUseVpnProxy(config, new Uri("https://zokoanime.video/api")));
    }

    [Fact]
    public void IsVpnRequiredForRequest_EnforcesFailClosedForFmhy_AndAllowsDirectMetadataAndIptv()
    {
        var config = new PluginConfiguration();
        config.Streaming.RequireVpnForUncertainProviders = true;

        Assert.True(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://vixsrc.to/movie/27205"), "vixsrc"));
        Assert.True(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://api.allanime.day/api"), "allanime"));
        Assert.True(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://www2.vavoo.to/live2/index"), "vavoo"));

        Assert.False(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://api.themoviedb.org/3/movie/27205")));
        Assert.False(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://iptv-org.github.io/iptv/countries/de.m3u"), "iptv-org-de"));
        Assert.False(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://raw.githubusercontent.com/Free-TV/IPTV/master/playlist.m3u8"), "free-tv"));

        config.Streaming.RequireVpnForUncertainProviders = false;
        Assert.False(SafeHttp.IsVpnRequiredForRequest(config, new Uri("https://vixsrc.to/movie/27205"), "vixsrc"));
    }
}
