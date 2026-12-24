using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class RequestOriginRewriterTests
{
    private static IHttpContextAccessor CreateAccessor(string scheme, string host, string? forwardedProto = null, string? forwardedHost = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Scheme = scheme;
        ctx.Request.Host = new HostString(host);
        if (!string.IsNullOrWhiteSpace(forwardedProto))
        {
            ctx.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
        }

        if (!string.IsNullOrWhiteSpace(forwardedHost))
        {
            ctx.Request.Headers["X-Forwarded-Host"] = forwardedHost;
        }

        return new HttpContextAccessor { HttpContext = ctx };
    }

    [Fact]
    public void RewriteSelfHostedUrl_UsesForwardedPublicOriginForTailnetStrmUrl()
    {
        var accessor = CreateAccessor("http", "127.0.0.1:8096", "https", "stream.example.com, proxy.internal");
        const string url = "https://stream-private.example.com/AnimeKai/Stream/consumet/hianime/8402.mkv?category=dub";

        var rewritten = RequestOriginRewriter.RewriteSelfHostedUrl(url, accessor, "https://fallback.example.com");
        rewritten.Should().Be("https://stream.example.com/AnimeKai/Stream/consumet/hianime/8402.mkv?category=dub");
    }

    [Fact]
    public void RewriteSelfHostedUrl_UsesTailnetOriginWhenClientConnectsOverTailnet()
    {
        var accessor = CreateAccessor("https", "stream-private.example.com");
        const string url = "https://stream.example.com/StreamHub/DirectStream/anime?aniListId=123&ep=1";

        var rewritten = RequestOriginRewriter.RewriteSelfHostedUrl(url, accessor, "https://stream.example.com");
        rewritten.Should().Be("https://stream-private.example.com/StreamHub/DirectStream/anime?aniListId=123&ep=1");
    }

    [Fact]
    public void RewriteSelfHostedUrl_FallsBackToPublicUrlWhenRequestHostIsLoopback()
    {
        var accessor = CreateAccessor("http", "127.0.0.1:8096");
        const string url = "http://127.0.0.1:8096/AnimeKai/ConsumetHls/hianime/8402/master.m3u8";

        var rewritten = RequestOriginRewriter.RewriteSelfHostedUrl(url, accessor, "https://stream.example.com/");
        rewritten.Should().Be("https://stream.example.com/AnimeKai/ConsumetHls/hianime/8402/master.m3u8");
    }

    [Fact]
    public void RewriteSelfHostedUrl_LeavesExternalCdnUrlsUntouched()
    {
        var accessor = CreateAccessor("https", "stream.example.com");
        const string url = "https://cdn.example.org/videos/ep1.m3u8";

        var rewritten = RequestOriginRewriter.RewriteSelfHostedUrl(url, accessor, "https://stream.example.com");
        rewritten.Should().Be(url);
    }
}
