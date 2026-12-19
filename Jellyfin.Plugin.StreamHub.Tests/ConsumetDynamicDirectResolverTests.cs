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
}
