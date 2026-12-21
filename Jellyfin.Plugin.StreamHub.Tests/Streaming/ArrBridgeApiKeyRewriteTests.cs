using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Controllers;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public class ArrBridgeApiKeyRewriteTests
{
    [Theory]
    [InlineData("/AnimeKai/Sabnzbd/api")]
    [InlineData("/StreamHub/Sabnzbd/api")]
    [InlineData("/animekai/newznab")]
    [InlineData("/STREAMHUB/NEWZNAB")]
    public async Task RewriteArrBridgeApiKeyAsync_StripsApiKeyAndCapturesItem(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.QueryString = new QueryString("?mode=queue&start=0&limit=0&category=animekai&apikey=test-sab-key&output=json");

        var nextCalled = false;
        await ArrBridgeApiKeyRewriteStartupFilter.RewriteArrBridgeApiKeyAsync(context, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.Items[ArrBridgeApiKeyRewriteStartupFilter.ArrApiKeyItemKey].Should().Be("test-sab-key");
        context.Request.Query.ContainsKey("apikey").Should().BeFalse();
        context.Request.Query["mode"].ToString().Should().Be("queue");
        context.Request.Query["start"].ToString().Should().Be("0");
        context.Request.Query["limit"].ToString().Should().Be("0");
        context.Request.Query["category"].ToString().Should().Be("animekai");
        context.Request.Query["output"].ToString().Should().Be("json");
    }

    [Fact]
    public async Task RewriteArrBridgeApiKeyAsync_LeavesNonArrBridgePathsUntouched()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/Users/Me";
        context.Request.QueryString = new QueryString("?apikey=jellyfin-token");

        await ArrBridgeApiKeyRewriteStartupFilter.RewriteArrBridgeApiKeyAsync(context, _ => Task.CompletedTask);

        context.Items.ContainsKey(ArrBridgeApiKeyRewriteStartupFilter.ArrApiKeyItemKey).Should().BeFalse();
        context.Request.Query["apikey"].ToString().Should().Be("jellyfin-token");
    }
}
