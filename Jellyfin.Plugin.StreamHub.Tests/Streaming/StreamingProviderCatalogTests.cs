using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public class StreamingProviderCatalogTests
{
    [Fact]
    public void Migration_CopiesLegacyBooleansAndIsIdempotent()
    {
        var cfg = new StreamingConfiguration
        {
            EnableHiAnime = true,
            EnableVidly = true,
            EnableDexter = true,
            DexterRequireVpn = false
        };

        StreamingConfigurationMigrator.EnsureMigrated(cfg);

        cfg.ProvidersMigrated.Should().BeTrue();
        cfg.EnabledProviders.Should().Contain(["zoko", "vidly", "dexter"]);
        cfg.SeerrEnabledProviders.Should().Contain(["zoko", "vidly", "dexter"]);
        cfg.RequireVpnForUncertainProviders.Should().BeFalse();

        // Simulate user turning off a provider after migration; re-running must not overwrite.
        cfg.EnabledProviders = ["vidly"];
        StreamingConfigurationMigrator.EnsureMigrated(cfg);
        cfg.EnabledProviders.Should().Equal("vidly");
    }

    [Fact]
    public void Migration_SelfHeals_WhenProvidersMigratedTrueButEnabledProvidersEmptyAndLegacyFlagsTrue()
    {
        var cfg = new StreamingConfiguration
        {
            EnableHiAnime = true,
            EnableAnimeGg = true,
            EnableAnimeHeaven = true,
            EnableFlixHq = true,
            EnableVidly = true,
            EnableAstra = true,
            EnableVidBolt = true,
            EnablePunkflix = true,
            EnableVidRift = true,
            EnableRive = true,
            EnableDexter = true,
            ProvidersMigrated = true,
            EnabledProviders = [],
            SeerrEnabledProviders = []
        };

        StreamingConfigurationMigrator.EnsureMigrated(cfg);

        cfg.EnabledProviders.Should().Contain(["zoko", "animegg", "animeheaven", "flix", "vidly", "astra", "vidbolt", "punkflix", "vidrift", "rive", "dexter"]);
        cfg.SeerrEnabledProviders.Should().Contain(["zoko", "animegg", "animeheaven", "flix", "vidly", "astra", "vidbolt", "punkflix", "vidrift", "rive", "dexter"]);
    }

    [Fact]
    public void Migration_RespectsExplicitDisable_WhenLegacyFlagsAreFalse()
    {
        var cfg = new StreamingConfiguration
        {
            ProvidersMigrated = true,
            EnabledProviders = [],
            SeerrEnabledProviders = []
        };

        StreamingConfigurationMigrator.EnsureMigrated(cfg);

        cfg.EnabledProviders.Should().BeEmpty();
        cfg.SeerrEnabledProviders.Should().BeEmpty();
    }

    [Fact]
    public void Catalog_CoversAllFmhyAndLiveTvProviders_AndKnownHosts()
    {
        StreamingProviderCatalog.Get("vixsrc")!.RequiresVpn.Should().BeTrue();
        StreamingProviderCatalog.Get("vidsrc")!.RequiresVpn.Should().BeTrue();
        StreamingProviderCatalog.Get("vidlink")!.RequiresVpn.Should().BeTrue();
        StreamingProviderCatalog.Get("anizone")!.RequiresVpn.Should().BeTrue();
        StreamingProviderCatalog.Get("allanime")!.RequiresVpn.Should().BeTrue();
        StreamingProviderCatalog.Get("vavoo")!.RequiresVpn.Should().BeTrue();

        StreamingProviderCatalog.Get("iptv-org-de")!.RequiresVpn.Should().BeFalse();
        StreamingProviderCatalog.Get("free-tv")!.RequiresVpn.Should().BeFalse();
        StreamingProviderCatalog.Get("kodinerds")!.RequiresVpn.Should().BeFalse();

        foreach (var descriptor in StreamingProviderCatalog.All)
        {
            foreach (var host in descriptor.KnownHosts)
            {
                SafeHttp.IsKnownSite(host).Should().BeTrue($"host '{host}' for '{descriptor.Id}' must be registered in SafeHttp.IsKnownSite");
            }
        }
    }
}
