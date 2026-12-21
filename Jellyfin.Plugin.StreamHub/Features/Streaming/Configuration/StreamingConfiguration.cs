using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

/// <summary>
/// Library link entry placing a StreamHub entry at the top of an existing Jellyfin library.
/// </summary>
public sealed class StreamingLibraryLink
{
    public string LibraryId { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
}

/// <summary>
/// Configuration for StreamHub direct streaming channels (Anime, Movies &amp; TV, Lossless Music),
/// OpenSubsonic API, playlist import, and catalog caching.
/// All external providers default to false until explicitly enabled by an administrator.
/// </summary>
public sealed class StreamingConfiguration
{
    public bool EnableStreamingChannels { get; set; }
    public string[] AllowedUserIds { get; set; } = [];

    // Direct Anime Sources (off by default; synced with EnabledProviders when mutated)
    private bool _enableHiAnime;
    public bool EnableHiAnime { get => _enableHiAnime; set { _enableHiAnime = value; SyncLegacyToggle("zoko", value); } }
    private bool _enableAnimeGg;
    public bool EnableAnimeGg { get => _enableAnimeGg; set { _enableAnimeGg = value; SyncLegacyToggle("animegg", value); } }
    private bool _enableAnimeHeaven;
    public bool EnableAnimeHeaven { get => _enableAnimeHeaven; set { _enableAnimeHeaven = value; SyncLegacyToggle("animeheaven", value); } }
    public bool AnimeProviderFallback { get; set; } = true;
    public bool PrepareNextEpisode { get; set; } = true;
    public bool HideAdultContent { get; set; } = true;
    public bool HideEcchiContent { get; set; } = true;
    public int MetadataCacheMinutes { get; set; } = 60;

    // Direct Movies & TV Sources (off by default; synced with EnabledProviders when mutated)
    public bool EnableFilmChannel { get; set; }
    private bool _enableFlixHq;
    public bool EnableFlixHq { get => _enableFlixHq; set { _enableFlixHq = value; SyncLegacyToggle("flix", value); } }
    private bool _enableVidly;
    public bool EnableVidly { get => _enableVidly; set { _enableVidly = value; SyncLegacyToggle("vidly", value); } }
    private bool _enableAstra;
    public bool EnableAstra { get => _enableAstra; set { _enableAstra = value; SyncLegacyToggle("astra", value); } }
    private bool _enableVidBolt;
    public bool EnableVidBolt { get => _enableVidBolt; set { _enableVidBolt = value; SyncLegacyToggle("vidbolt", value); } }
    private bool _enablePunkflix;
    public bool EnablePunkflix { get => _enablePunkflix; set { _enablePunkflix = value; SyncLegacyToggle("punkflix", value); } }
    private bool _enableVidRift;
    public bool EnableVidRift { get => _enableVidRift; set { _enableVidRift = value; SyncLegacyToggle("vidrift", value); } }
    private bool _enableRive;
    public bool EnableRive { get => _enableRive; set { _enableRive = value; SyncLegacyToggle("rive", value); } }
    private bool _enableDexter;
    public bool EnableDexter { get => _enableDexter; set { _enableDexter = value; SyncLegacyToggle("dexter", value); } }
    public bool DexterRequireVpn { get; set; } = true;
    public bool EnableDexterLibrarySync { get; set; }
    public string DexterLibraryName { get; set; } = "Dexter";
    public string DexterStoragePath { get; set; } = "/data/streams/dexter";
    public string DexterSubscribedItems { get; set; } = string.Empty;
    public bool EnableDexterTrending { get; set; } = false;
    public int DexterTrendingLimit { get; set; } = 25;
    public bool DexterSyncMovies { get; set; } = true;
    public bool DexterSyncTv { get; set; } = true;
    public bool DexterIntegrateIntoMainLibraries { get; set; } = true;
    public bool EnableUnavailableMediaCleanup { get; set; } = true;
    public int UnavailableCleanupGraceDays { get; set; } = 7;
    public DateTime? DexterLastOnlineUtc { get; set; }
    public int FilmMaxHeight { get; set; }
    public bool FilmPreferH264 { get; set; } = true;
    public string TmdbApiKey { get; set; } = string.Empty;

    // Lossless Music & OpenSubsonic (off by default)
    public bool EnableMusicChannel { get; set; }
    public string MusicApiUrl { get; set; } = string.Empty;
    public bool MusicPreferExplicit { get; set; } = true;
    public bool EnableOnlineSearch { get; set; } = true;
    public string StreamingNavigationMode { get; set; } = "Channels";
    public List<StreamingLibraryLink> StreamingLibraryLinks { get; set; } = [];
    public bool EnableMonochrome { get; set; }
    public string[] MusicPlayOrder { get; set; } = ["monochrome", "youtube"];
    public string[] MusicSearchOrder { get; set; } = ["monochrome", "deezer"];
    public bool MusicPrefetch { get; set; } = true;
    public bool EnableDeezer { get; set; }
    public bool EnablePlaylistImport { get; set; }
    public bool ImportSpotifyLinks { get; set; }
    public int MusicCacheMb { get; set; } = 4096;
    public bool MusicAllowLossy { get; set; } = true;
    public bool EnableYouTubeMusic { get; set; }
    public string YtDlpPath { get; set; } = string.Empty;
    public string DenoPath { get; set; } = string.Empty;
    public string YouTubeProxy { get; set; } = string.Empty;
    public string MusicLibraryFolder { get; set; } = string.Empty;
    public string LastFmApiKey { get; set; } = string.Empty;
    public bool EnableSubsonic { get; set; }
    public bool SubsonicPreferLossless { get; set; } = true;
    public SubsonicPassword[] SubsonicPasswords { get; set; } = [];
    public int CacheRevision { get; set; }

    // Centralized provider selection & unified VPN / Seerr / Live TV settings
    public string[] EnabledProviders { get; set; } = [];
    public string[] SeerrEnabledProviders { get; set; } = [];
    public bool ProvidersMigrated { get; set; }
    public bool RequireVpnForUncertainProviders { get; set; } = true;
    public bool PreferHighestQualityOnSeerrScan { get; set; } = true;
    public bool DeduplicateStreamsAcrossProviders { get; set; } = true;
    public string LiveTvCountries { get; set; } = "DE,AT,CH";
    public string LiveTvVavooProxyUrl { get; set; } = string.Empty;
    public string LiveTvExportPath { get; set; } = string.Empty;

    public bool IsProviderEnabled(string id)
    {
        StreamingConfigurationMigrator.EnsureMigrated(this);
        return EnabledProviders.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsSeerrProviderEnabled(string id)
    {
        StreamingConfigurationMigrator.EnsureMigrated(this);
        return SeerrEnabledProviders.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    private void SyncLegacyToggle(string id, bool enabled)
    {
        if (!ProvidersMigrated)
        {
            return;
        }

        var set = new HashSet<string>(EnabledProviders ?? [], StringComparer.OrdinalIgnoreCase);
        if (enabled)
        {
            set.Add(id);
        }
        else
        {
            set.Remove(id);
        }

        EnabledProviders = set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

/// <summary>
/// Performs automatic, idempotent one-time migration from legacy per-provider booleans
/// to the unified <see cref="StreamingConfiguration.EnabledProviders"/> list.
/// </summary>
public static class StreamingConfigurationMigrator
{
    public static void EnsureMigrated(StreamingConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var hasEnabled = config.EnabledProviders is { Length: > 0 };
        var anyLegacyEnabled = StreamingProviderCatalog.All.Any(d => d.LegacyEnabledSelector?.Invoke(config) == true);

        // Self-heal broken state where ProvidersMigrated=true but EnabledProviders[] is empty despite legacy flags=true.
        if (config.ProvidersMigrated && (hasEnabled || !anyLegacyEnabled))
        {
            return;
        }

        var enabled = new HashSet<string>(config.EnabledProviders ?? [], StringComparer.OrdinalIgnoreCase);
        var seerrEnabled = new HashSet<string>(config.SeerrEnabledProviders ?? [], StringComparer.OrdinalIgnoreCase);

        foreach (var descriptor in StreamingProviderCatalog.All)
        {
            if (descriptor.LegacyEnabledSelector?.Invoke(config) == true)
            {
                enabled.Add(descriptor.Id);
                if (descriptor.SupportsSeerrScan)
                {
                    seerrEnabled.Add(descriptor.Id);
                }
            }
        }

        if (!config.DexterRequireVpn)
        {
            config.RequireVpnForUncertainProviders = false;
        }

        config.EnabledProviders = enabled.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
        config.SeerrEnabledProviders = seerrEnabled.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
        config.ProvidersMigrated = true;
    }

    public static void SyncLegacyFlagsFromEnabledProviders(StreamingConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var set = new HashSet<string>(config.EnabledProviders ?? [], StringComparer.OrdinalIgnoreCase);
        config.EnableHiAnime = set.Contains("zoko");
        config.EnableAnimeGg = set.Contains("animegg");
        config.EnableAnimeHeaven = set.Contains("animeheaven");
        config.EnableFlixHq = set.Contains("flix");
        config.EnableVidly = set.Contains("vidly");
        config.EnableAstra = set.Contains("astra");
        config.EnableVidBolt = set.Contains("vidbolt");
        config.EnablePunkflix = set.Contains("punkflix");
        config.EnableVidRift = set.Contains("vidrift");
        config.EnableRive = set.Contains("rive");
        config.EnableDexter = set.Contains("dexter");
    }
}

/// <summary>
/// Static helpers for accessing <see cref="StreamingConfiguration"/> and user authorization.
/// </summary>
public static class StreamingRuntime
{
    public static StreamingConfiguration Config =>
        Plugin.Instance?.Configuration?.Streaming ?? new StreamingConfiguration();

    public static string[] Ordered(string[]? saved, params string[] known) =>
        (saved ?? []).Where(s => known.Contains(s)).Concat(known).Distinct().ToArray();

    public static bool Allows(Guid id) =>
        id != Guid.Empty
        && Config is { EnableStreamingChannels: true } c
        && c.AllowedUserIds.Any(value => Guid.TryParse(value, out var allowed) && allowed == id);
}
