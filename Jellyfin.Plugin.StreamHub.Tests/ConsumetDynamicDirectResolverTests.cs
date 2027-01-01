using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class ConsumetDynamicDirectResolverTests
{
    [Fact]
    public void PluginConfiguration_ShouldEnableDynamicDirectWithSensibleDefaults()
    {
        var cfg = new PluginConfiguration();
        cfg.ConsumetDynamicDirectEnabled.Should().BeTrue();
        cfg.ConsumetDynamicDirectProviderMap.Should().Be("hianime=zoko,zoro=zoko");
        cfg.ConsumetDynamicDirectFallbackToConsumet.Should().BeTrue();
        cfg.ConsumetDynamicDirectTimeoutSeconds.Should().Be(12);
    }

    [Fact]
    public void ParseProviderMap_ShouldParseValidEntriesAndIgnoreInvalidOnes()
    {
        var map = ConsumetDynamicDirectResolver.ParseProviderMap("hianime=zoko; zoro=ZOKO, gogoanime=invalid, bad");
        map.Should().HaveCount(2);
        map["hianime"].Should().Be("zoko");
        map["zoro"].Should().Be("zoko");
        map.Should().NotContainKey("gogoanime");
    }

    [Fact]
    public void IsDirectEnabledFor_ShouldRespectFlagsMappingAndStreamingSource()
    {
        var cfg = new PluginConfiguration();
        cfg.Streaming.EnableStreamingChannels = true;
        cfg.Streaming.EnableHiAnime = true;

        ConsumetDynamicDirectResolver.IsDirectEnabledFor(cfg, "hianime", out var src).Should().BeTrue();
        src.Should().Be("zoko");

        ConsumetDynamicDirectResolver.IsDirectEnabledFor(cfg, "gogoanime", out _).Should().BeFalse();

        cfg.ConsumetDynamicDirectEnabled = false;
        ConsumetDynamicDirectResolver.IsDirectEnabledFor(cfg, "hianime", out _).Should().BeFalse();

        cfg.ConsumetDynamicDirectEnabled = true;
        cfg.Streaming.EnableHiAnime = false;
        ConsumetDynamicDirectResolver.IsDirectEnabledFor(cfg, "hianime", out _).Should().BeFalse();
    }

    [Fact]
    public void ParseHiAnimeServerMapping_ShouldExtractUniqueMalAndEpisode()
    {
        var subHash = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://zokoanime.video/stream/mal/49891/1/sub"));
        var dubHash = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://zokoanime.video/stream/mal/49891/1/dub"));
        var html = $"<div data-hash=\"{subHash}\"></div><div data-hash=\"{dubHash}\"></div>";

        var mapping = ConsumetDynamicDirectResolver.ParseHiAnimeServerMapping(html);
        mapping.Should().NotBeNull();
        mapping!.Value.MalId.Should().Be(49891);
        mapping.Value.EpisodeNumber.Should().Be(1);
    }

    [Fact]
    public void ParseHiAnimeServerMapping_ShouldReturnNullWhenAmbiguousOrMissing()
    {
        var hash1 = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://zokoanime.video/stream/mal/49891/1/sub"));
        var hash2 = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://zokoanime.video/stream/mal/49891/2/sub"));

        ConsumetDynamicDirectResolver.ParseHiAnimeServerMapping($"<div data-hash=\"{hash1}\"></div><div data-hash=\"{hash2}\"></div>")
            .Should().BeNull();
        ConsumetDynamicDirectResolver.ParseHiAnimeServerMapping("<div data-hash=\"not-base64!!!\"></div>")
            .Should().BeNull();
        ConsumetDynamicDirectResolver.ParseHiAnimeServerMapping(string.Empty)
            .Should().BeNull();
    }

    [Fact]
    public async Task TryResolveAsync_ShouldReturnNullWhenDisabledOrProviderUnmapped()
    {
        using var http = new SafeHttp();
        var resolver = new ConsumetDynamicDirectResolver(
            new IAnimeSource[] { new HiAnimeSource(http) },
            http,
            NullLogger<ConsumetDynamicDirectResolver>.Instance);

        var disabledCfg = new PluginConfiguration { ConsumetDynamicDirectEnabled = false };
        (await resolver.TryResolveAsync("hianime", "26625", "sub", disabledCfg, CancellationToken.None))
            .Should().BeNull();

        var unmappedCfg = new PluginConfiguration { ConsumetDynamicDirectEnabled = true, ConsumetDynamicDirectProviderMap = "hianime=zoko" };
        (await resolver.TryResolveAsync("gogoanime", "26625", "sub", unmappedCfg, CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public void BuildFfmpegProcessStartInfo_ShouldPropagateCustomHeadersToInputs()
    {
        var headers = new Dictionary<string, string>
        {
            ["Referer"] = "https://zokoanime.video/",
            ["Origin"] = "https://zokoanime.video"
        };
        var subs = new List<ConsumetSubtitle>
        {
            new() { Url = "https://cdn.example/en.vtt", Lang = "English" }
        };

        var psi = MkvRemuxHelper.BuildFfmpegProcessStartInfo(
            "https://cdn.example/master.m3u8",
            "https://cdn.example/alt.m3u8",
            "dub",
            subs,
            0,
            new List<(string LangCode, string Title)>(),
            "/tmp/out.mkv",
            isPipe: false,
            isYtDub: false,
            headers: headers);

        psi.ArgumentList.Should().Contain("-user_agent");
        psi.ArgumentList.Should().Contain("-headers");
        psi.ArgumentList.Should().Contain(a => a.Contains("Referer: https://zokoanime.video/", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildLoopbackDirectProxyUrl_ShouldEncodeUpstreamAndReferer()
    {
        var headers = new Dictionary<string, string> { ["Referer"] = "https://zokoanime.video/" };
        var url = MkvRemuxHelper.BuildLoopbackDirectProxyUrl("https://hls.dramahot.top/p/test/master.m3u8", headers);

        url.Should().StartWith("http://127.0.0.1:8096/AnimeKai/DirectProxy/playlist.m3u8?u=");
        url.Should().Contain(Uri.EscapeDataString("https://hls.dramahot.top/p/test/master.m3u8"));
        url.Should().Contain("&ref=" + Uri.EscapeDataString("https://zokoanime.video/"));
    }

    [Fact]
    public void BuildLoopbackDirectProxyUrl_ShouldUseDefaultRefererWhenMissing()
    {
        var url = MkvRemuxHelper.BuildLoopbackDirectProxyUrl("https://hls.dramahot.top/p/test/master.m3u8", null);

        url.Should().Contain("&ref=" + Uri.EscapeDataString("https://zokoanime.video/"));
    }

    [Fact]
    public void RewriteConsumetHlsPlaylist_ShouldFlipDubDefaultAndInjectSubtitles()
    {
        var raw = "#EXTM3U\n"
            + "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aac\",NAME=\"Japanese\",DEFAULT=YES,AUTOSELECT=YES,LANGUAGE=\"ja\",URI=\"http://consumet-proxy:3000/anime/hianime/stream/26631/ja.m3u8\"\n"
            + "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aac\",NAME=\"English\",DEFAULT=NO,AUTOSELECT=NO,LANGUAGE=\"en\",URI=\"http://consumet-proxy:3000/anime/hianime/stream/26631/en.m3u8\"\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=5500000,RESOLUTION=1920x1080,AUDIO=\"aac\"\n"
            + "http://consumet-proxy:3000/anime/hianime/stream/26631/1080.m3u8\n";

        var rewritten = MkvRemuxHelper.RewriteConsumetHlsPlaylist(raw, "http://consumet-proxy:3000", "hianime", "26631", "dub", preferGerman: true, hasEnglishSubtitle: true);

        rewritten.Should().Contain("NAME=\"English\",DEFAULT=YES,AUTOSELECT=YES,LANGUAGE=\"en\"");
        rewritten.Should().Contain("NAME=\"Japanese\",DEFAULT=NO,AUTOSELECT=NO,LANGUAGE=\"ja\"");
        rewritten.IndexOf("NAME=\"English\"", StringComparison.Ordinal).Should().BeLessThan(rewritten.IndexOf("NAME=\"Japanese\"", StringComparison.Ordinal));
        rewritten.Should().Contain("#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subs\",NAME=\"English\",DEFAULT=NO,AUTOSELECT=YES,LANGUAGE=\"en\",URI=\"/AnimeKai/ConsumetHls/hianime/26631/sub_0.m3u8?category=sub\"");
        rewritten.Should().Contain("SUBTITLES=\"subs\"");
        rewritten.Should().NotContain("http://consumet-proxy:3000/");
    }

    [Fact]
    public void InjectEnglishSubtitle_ShouldAddSubtitleMediaAndAttributeToDirectProxyPlaylist()
    {
        var raw = "#EXTM3U\n"
            + "#EXT-X-VERSION:4\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=3000000,RESOLUTION=1280x720\n"
            + "/AnimeKai/DirectProxy/playlist.m3u8?u=https%3A%2F%2Fhls.dramahot.top%2F720.m3u8&ref=https%3A%2F%2Fzokoanime.video%2F\n";

        var updated = MkvRemuxHelper.InjectEnglishSubtitle(raw, "hianime", "8129");

        updated.Should().Contain("#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subs\",NAME=\"English\",DEFAULT=NO,AUTOSELECT=YES,LANGUAGE=\"en\",URI=\"/AnimeKai/ConsumetHls/hianime/8129/sub_0.m3u8?category=sub\"");
        updated.Should().Contain("#EXT-X-STREAM-INF:BANDWIDTH=3000000,RESOLUTION=1280x720,SUBTITLES=\"subs\"");
    }

    [Fact]
    public void BuildSubtitleMediaPlaylist_ShouldReturnValidRfc8216PlaylistPointingToVtt()
    {
        var playlist = MkvRemuxHelper.BuildSubtitleMediaPlaylist("hianime", "26633");

        playlist.Should().StartWith("#EXTM3U\n");
        playlist.Should().Contain("#EXTINF:");
        playlist.Should().Contain("/AnimeKai/ConsumetHls/hianime/26633/sub_0.vtt?category=sub");
        playlist.Should().Contain("#EXT-X-ENDLIST");
    }

    [Fact]
    public async Task TryResolveAsync_ShouldSkipUnhealthySourceWhenCircuitBreakerOpen()
    {
        using var http = new SafeHttp();
        var health = new VideoHealth();
        for (var i = 0; i < 3; i++)
        {
            health.Failed("zoko", new System.Net.Http.HttpRequestException("502 Bad Gateway"), CancellationToken.None);
        }

        health.Usable("zoko").Should().BeFalse();

        var resolver = new ConsumetDynamicDirectResolver(
            new IAnimeSource[] { new HiAnimeSource(http) },
            http,
            NullLogger<ConsumetDynamicDirectResolver>.Instance,
            health);

        var cfg = new PluginConfiguration
        {
            ConsumetDynamicDirectEnabled = true,
            ConsumetDynamicDirectFallbackToConsumet = true,
        };
        cfg.Streaming.EnableStreamingChannels = true;
        cfg.Streaming.EnableHiAnime = true;

        (await resolver.TryResolveAsync("hianime", "26625", "sub", cfg, CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public void Hls_FirstMediaUri_ShouldResolveMasterAndMediaEntries()
    {
        var master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1000000\n720p/index.m3u8\n";
        var masterBase = new Uri("https://cdn.example/stream/master.m3u8");
        Hls.FirstMediaUri(master, masterBase).Should().Be(new Uri("https://cdn.example/stream/720p/index.m3u8"));

        var media = "#EXTM3U\n#EXTINF:6.0,\nseg0.ts\n#EXTINF:6.0,\nseg1.ts\n";
        var mediaBase = new Uri("https://cdn.example/stream/720p/index.m3u8");
        Hls.FirstMediaUri(media, mediaBase).Should().Be(new Uri("https://cdn.example/stream/720p/seg0.ts"));

        Hls.FirstMediaUri("#EXTM3U\n#EXT-X-ENDLIST\n", mediaBase).Should().BeNull();
    }
}
