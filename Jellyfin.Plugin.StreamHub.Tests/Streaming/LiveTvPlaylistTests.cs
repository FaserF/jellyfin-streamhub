using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public class LiveTvPlaylistTests
{
    [Fact]
    public void ParseM3u_And_Deduplicate_MergesChannelsAndPrefersHttps()
    {
        const string m3u = """
            #EXTM3U x-tvg-url="https://epg.example.com/de.xml.gz"
            #EXTINF:-1 tvg-id="DasErste.de" group-title="Vollprogramm" tvg-country="DE",Das Erste HD
            http://cdn.example.com/daserste.m3u8
            #EXTINF:-1 tvg-id="DasErste.de" group-title="Vollprogramm" tvg-country="DE",Das Erste HD
            https://cdn.example.com/daserste.m3u8
            """;

        var (channels, epg) = LiveTvPlaylistService.ParseM3u("iptv-org-de", m3u);
        epg.Should().Be("https://epg.example.com/de.xml.gz");
        channels.Should().HaveCount(2);

        var deduped = LiveTvPlaylistService.DeduplicateChannels(channels);
        deduped.Should().ContainSingle();
        deduped[0].StreamUrl.Should().StartWith("https://");
    }

    [Fact]
    public void ParseVavooJson_RewritesUrlThroughVavooProxyWhenConfigured()
    {
        const string json = """
            [{"group":"Germany","logo":"https://img/logo.png","name":"ZDF HD","tvg_id":"ZDF.de","url":"https://vavoo.to/live2/play3/123.m3u8"}]
            """;

        var channels = LiveTvPlaylistService.ParseVavooJson("vavoo", json, "http://vavoo-proxy:8888");
        channels.Should().ContainSingle();
        channels[0].Name.Should().Be("ZDF HD");
        channels[0].StreamUrl.Should().Be("http://vavoo-proxy:8888/proxy/hls/manifest.m3u8?d=https%3A%2F%2Fvavoo.to%2Flive2%2Fplay3%2F123.m3u8");
    }
}
