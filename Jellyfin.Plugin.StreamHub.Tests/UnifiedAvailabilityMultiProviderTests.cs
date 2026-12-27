using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class UnifiedAvailabilityMultiProviderTests
{
    [Fact]
    public void SourceRegistry_IsEnabledForSeerr_ShouldAllowSeerrProvidersWhenUiChannelsDisabled()
    {
        var cfg = new StreamingConfiguration
        {
            EnableStreamingChannels = false,
            ProvidersMigrated = true,
            EnabledProviders = ["dexter"],
            SeerrEnabledProviders = ["zoko", "animegg", "animeheaven", "dexter"],
        };

        SourceRegistry.IsEnabled("animegg", cfg).Should().BeFalse();
        SourceRegistry.IsEnabledForSeerr("animegg", cfg).Should().BeTrue();
        SourceRegistry.IsEnabledForSeerr("zoko", cfg).Should().BeTrue();
        SourceRegistry.IsEnabledForSeerr("dexter", cfg).Should().BeTrue();
        SourceRegistry.IsEnabledForSeerr("allanime", cfg).Should().BeFalse();
    }

    [Fact]
    public void ListConfiguredSources_ShouldIncludeDexterAndEnabledDirectAnimeProviders()
    {
        var cfg = new PluginConfiguration
        {
            ConsumetApiUrl = "http://consumet-proxy:3000",
            Streaming = new StreamingConfiguration
            {
                EnableStreamingChannels = false,
                ProvidersMigrated = true,
                EnabledProviders = ["dexter"],
                SeerrEnabledProviders = ["zoko", "animegg", "animeheaven", "dexter"],
            },
        };

        var sources = UnifiedAvailabilityService.ListConfiguredSources(cfg);
        sources.Should().Contain("direct:dexter");
        sources.Should().Contain("direct:zoko");
        sources.Should().Contain("direct:animegg");
        sources.Should().Contain("direct:animeheaven");
        sources.Should().Contain("consumet");
    }

    [Fact]
    public void BuildProwlarrQueries_ShouldIncludeSeasonGermanAndAltTitleDual()
    {
        var queries = UnifiedAvailabilityService.BuildProwlarrQueries(
            "A Wild Last Boss Appeared",
            "Yasei no Last Boss ga Arawareta",
            season: 1,
            mediaType: "tv");

        queries.Should().Contain("A Wild Last Boss Appeared S01");
        queries.Should().Contain("A Wild Last Boss Appeared S01 german");
        queries.Should().Contain("Yasei no Last Boss ga Arawareta dual");
        queries.Count.Should().BeLessThanOrEqualTo(4);
    }

    [Fact]
    public void ParseReleaseSignals_ShouldRecognizeGermanDlAsDualAudioAndIgnoreGersub()
    {
        var (qDe, aDe, dubDe, _) = UnifiedAvailabilityService.ParseReleaseSignals(
            "A.Wild.Last.Boss.Appeared.S01E01.GERMAN.DL.ANiME.1080p.WEB.H264-GERTv");
        qDe.Should().Contain("1080p");
        dubDe.Should().BeTrue();
        aDe.Should().Contain(new[] { "deu", "jpn" });

        var (_, _, dubSub, hasSub) = UnifiedAvailabilityService.ParseReleaseSignals(
            "Some.Show.S01E01.GERMAN.SUB.1080p.WEB-DL");
        dubSub.Should().BeFalse();
        hasSub.Should().BeTrue();
    }

    [Fact]
    public void MatchesRequestedTitle_ShouldRejectUnrelatedKeywordCollisions()
    {
        UnifiedAvailabilityService.MatchesRequestedTitle(
            "[Judas] Yasei no Last Boss ga Arawareta [A Wild Last Boss Appeared] [Season 01] [Dual-Audio]",
            "A Wild Last Boss Appeared",
            "Yasei no Last Boss ga Arawareta").Should().BeTrue();

        UnifiedAvailabilityService.MatchesRequestedTitle(
            "[DB] Full Metal Panic? Fumoffu [Dual Audio 10bit BD720p]",
            "Fluffy Paradise",
            "Mofunade").Should().BeFalse();

        UnifiedAvailabilityService.MatchesRequestedTitle(
            "[Tenrai-Sensei] KonoSuba [Dual Audio]",
            "Noble Reincarnation",
            "Kizoku Tensei").Should().BeFalse();
    }
}
