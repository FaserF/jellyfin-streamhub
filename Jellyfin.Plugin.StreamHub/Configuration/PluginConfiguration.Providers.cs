using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.StreamHub.Configuration;

public partial class PluginConfiguration
{
    public string ConsumetIntegrationMode { get; set; } = "DedicatedLibrary";

    /// <summary>
    /// Gets or sets the base URL for the Consumet API container (default: http://consumet-proxy:3000 on docker network).
    /// </summary>
    public string ConsumetApiUrl { get; set; } = "http://consumet-proxy:3000";

    /// <summary>
    /// Gets or sets the scraper provider name inside Consumet (default: "hianime", options: "zoro", "gogoanime", "animepahe").
    /// </summary>
    public string ConsumetProvider { get; set; } = "hianime";

    /// <summary>
    /// Gets or sets the target library folder for Consumet on-demand streaming series.
    /// </summary>
    public string ConsumetTargetLibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets comma-separated subscribed anime show slugs to synchronize (e.g. "frieren-beyond-journeys-end,steins-gate").
    /// </summary>
    public string ConsumetSubscribedShows { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the default audio preference for Consumet streams ("sub" [Default: Japanese] or "dub" [English]).
    /// </summary>
    public string ConsumetPreferredAudio { get; set; } = "sub";

    /// <summary>
    /// Gets or sets the preferred display/folder title language for Consumet anime
    /// ("en" [Default: English], "de" [German], "romaji", "native", or any ISO language code).
    /// </summary>
    public string ConsumetPreferredTitleLanguage { get; set; } = "en";

    /// <summary>
    /// Gets or sets a value indicating whether a Consumet playback URL first tries a native direct API source before using Consumet (default: true).
    /// </summary>
    public bool ConsumetDynamicDirectEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the Consumet provider to native source mapping used by dynamic direct playback (default: "hianime=zoko,zoro=zoko").
    /// Remove a mapping to let that provider stay on Consumet, or clear the value to disable all dynamic direct playback.
    /// </summary>
    public string ConsumetDynamicDirectProviderMap { get; set; } = "hianime=zoko,zoro=zoko";

    /// <summary>
    /// Gets or sets a value indicating whether Consumet is used when the preferred native direct source cannot resolve the episode (default: true).
    /// </summary>
    public bool ConsumetDynamicDirectFallbackToConsumet { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum seconds a dynamic direct API lookup may take before Consumet fallback (default: 12).
    /// </summary>
    public int ConsumetDynamicDirectTimeoutSeconds { get; set; } = 12;

    /// <summary>
    /// Gets or sets a value indicating whether subtitles should be enabled by default on Consumet streams (default: false).
    /// </summary>
    public bool ConsumetEnableSubtitlesByDefault { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether known watermarked anime providers or hosts are deprioritized behind clean sources without re-encoding (default: true).
    /// </summary>
    public bool DeprioritizeWatermarkedSources { get; set; } = true;

    /// <summary>
    /// Gets or sets comma-separated provider IDs or host suffixes considered watermarked (default: "zoko,hianime,hianime.at,hianime.fm").
    /// </summary>
    public string WatermarkedProvidersOrHosts { get; set; } = "zoko,hianime,hianime.at,hianime.fm";

    /// <summary>
    /// Gets or sets a value indicating whether AnimeKai should scan all Jellyfin TV/Anime libraries and fill missing episodes (default: true).
    /// </summary>
    public bool EnableAnimeKaiGlobalGapFill { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether AnimeKai gap-fill also includes Season 0 specials / OVAs (default: true).
    /// </summary>
    public bool EnableAnimeKaiSpecialsFill { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether AnimeKai should supplement missing English dubs with [AnimeKai-EN-Dub] .strm files (default: true).
    /// </summary>
    public bool EnableAnimeKaiEnDubSupplement { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether rotating trending/popular anime auto-sync is enabled (default: false).
    /// </summary>
    public bool EnableConsumetTrending { get; set; } = false;

    /// <summary>
    /// Gets or sets the upstream feed for rotating trending auto-sync ("top-airing", "trending", "most-popular", or "most-favorite").
    /// </summary>
    public string ConsumetTrendingFeed { get; set; } = "top-airing";

    /// <summary>
    /// Gets or sets the maximum number of trending anime titles to sync (default: 10).
    /// </summary>
    public int ConsumetTrendingLimit { get; set; } = 10;

    /// <summary>
    /// Gets or sets the grace period in days before removing a trending series that dropped off the feed (default: 7).
    /// </summary>
    public int ConsumetTrendingGraceDays { get; set; } = 7;

    /// <summary>
    /// Gets or sets the maximum episode count for auto-synced trending series (default: 150, 0 = unlimited).
    /// </summary>
    public int ConsumetMaxTrendingEpisodes { get; set; } = 150;

    /// <summary>
    /// Gets or sets the minimum release year for auto-synced trending series (default: 2012, 0 = any).
    /// </summary>
    public int ConsumetMinYear { get; set; } = 2012;

    /// <summary>
    /// Gets or sets a comma-separated blocklist of slugs or title substrings to permanently ignore during auto-sync.
    /// </summary>
    public string ConsumetExcludedShows { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether hygiene tasks may delete media that has an active or completed Seerr request.
    /// Default is false (protect requested media).
    /// </summary>
    public bool AllowDeleteRequestedMedia { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether hygiene tasks should only report planned deletions without modifying files.
    /// </summary>
    public bool HygieneDryRun { get; set; }

    /// <summary>
    /// Gets or sets the maximum episodes synced per series (0 = unlimited). When &gt; 0, only the newest N episodes are synced.
    /// </summary>
    public int ConsumetMaxEpisodesPerSeries { get; set; }

    /// <summary>
    /// Gets or sets the maximum total episode count allowed for a series to be synced or kept (0 = unlimited, e.g. 400).
    /// </summary>
    public int ConsumetMaxSyncEpisodes { get; set; }

    // ==========================================
    // Seerr Integration & User Request Portal
    // ==========================================

    /// <summary>
    /// Gets or sets the Seerr (Jellyseerr) base URL (e.g. http://jellyseerr:5055).
    /// </summary>
    public string SeerrUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Seerr API Key.
    /// </summary>
    public string SeerrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether Seerr/user notifications are enabled on request fulfillment.
    /// </summary>
    public bool EnableNotifications { get; set; } = true;

    /// <summary>
    /// Gets or sets the default fulfillment mode for requested anime ("Stream" or "Download").
    /// </summary>
    public string FulfillmentMode { get; set; } = "Stream";

    // ==========================================
    // *Arr (Prowlarr / Sonarr / Radarr) Newznab & SABnzbd Provider
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether the Newznab indexer and SABnzbd emulation endpoints are enabled.
    /// </summary>
    public bool EnableArrIndexer { get; set; } = true;

    /// <summary>
    /// Gets or sets the API key required by Prowlarr, Sonarr, and Radarr for Newznab and SABnzbd endpoints.
    /// </summary>
    public string ArrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the fulfillment mode when an *Arr app grabs a release ("Strm" [Default] or "MkvImport").
    /// </summary>
    public string ArrFulfillmentMode { get; set; } = "Strm";

    /// <summary>
    /// Gets or sets the target download directory used when ArrFulfillmentMode is "MkvImport".
    /// </summary>
    public string ArrDownloadPath { get; set; } = string.Empty;

    // ==========================================
    // Movies & TV Streaming Gateway (Non-Anime, Zero-Torrent)
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether non-anime Movie streaming is enabled.
    /// </summary>
    public bool EnableMoviesProvider { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether non-anime TV Show streaming is enabled.
    /// </summary>
    public bool EnableTvProvider { get; set; } = false;

    /// <summary>
    /// Gets or sets the comma-separated priority list of Movie/TV providers in consumet-proxy.
    /// </summary>
    public string MovieProvidersPriority { get; set; } = "flixhq,sflix,himovies,goku,dramacool";

    /// <summary>
    /// Gets or sets the dedicated storage root for Movie .strm and .nfo files.
    /// </summary>
    public string MoviesStoragePath { get; set; } = "/data/streams/movies";

    /// <summary>
    /// Gets or sets the dedicated storage root for TV Show .strm and .nfo files.
    /// </summary>
    public string TvStoragePath { get; set; } = "/data/streams/tv";

    /// <summary>
    /// Gets or sets a value indicating whether Trending Movies are automatically provisioned.
    /// </summary>
    public bool EnableTrendingMovies { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether Trending TV Shows are automatically provisioned.
    /// </summary>
    public bool EnableTrendingTv { get; set; } = false;

    /// <summary>
    /// Gets or sets the maximum number of Trending Movies to auto-provision.
    /// </summary>
    public int TrendingMoviesLimit { get; set; } = 10;

    /// <summary>
    /// Gets or sets the maximum number of Trending TV Shows to auto-provision.
    /// </summary>
    public int TrendingTvLimit { get; set; } = 10;

    // ==========================================
    // Security & Encryption (TLS / HMAC / Proxy Auth)
    // ==========================================

    /// <summary>
    /// Gets or sets the shared API key sent via X-Proxy-Api-Key to consumet-proxy.
    /// </summary>
    public string ConsumetProxyApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the HMAC-SHA256 secret used to sign /AnimeKai/Stream and /MovieTv/Stream URLs.
    /// </summary>
    public string StreamSigningSecret { get; set; } = string.Empty;

    // ==========================================
    // Universal VPN & Privacy Routing
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether universal VPN routing is enabled for legally uncertain providers.
    /// </summary>
    public bool EnableVpn { get; set; } = false;

    /// <summary>
    /// Gets or sets the VPN mode ("Off", "HttpProxy", "Socks5Proxy", or "KomodoOnDemand").
    /// </summary>
    public string VpnMode { get; set; } = "Off";

    /// <summary>
    /// Gets or sets the HTTP/SOCKS5 proxy URL exposed by the VPN container (e.g. http://vpn-proxy:8888).
    /// </summary>
    public string VpnProxyUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the routing scope ("UncertainOnly" [default] or "All").
    /// </summary>
    public string VpnRouteScope { get; set; } = "UncertainOnly";

    /// <summary>
    /// Gets or sets the preferred PrivadoVPN / VPN exit country code (CH, NL, AL, DE, US, GB).
    /// </summary>
    public string VpnPreferredCountry { get; set; } = "CH";

    /// <summary>
    /// Gets or sets the Komodo Core URL for on-demand VPN stack startup (e.g. http://127.0.0.1:9120).
    /// </summary>
    public string VpnKomodoUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Komodo API Key for on-demand VPN stack startup.
    /// </summary>
    public string VpnKomodoApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Komodo API Secret for on-demand VPN stack startup.
    /// </summary>
    public string VpnKomodoApiSecret { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Komodo Stack ID for the VPN container (e.g. privado-exit-node).
    /// </summary>
    public string VpnKomodoStackId { get; set; } = string.Empty;

    // ==========================================
    // YouTube Fan-Dub Fallback (via Jellyfin.Plugin.YouTube)
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether YouTube Fan-Dub fallback is enabled when Consumet lacks an English dub.
    /// </summary>
    public bool EnableYouTubeFanDubFallback { get; set; } = true;

    /// <summary>
    /// Gets or sets the internal Jellyfin base URL used to query FaserF's YouTube plugin API.
    /// </summary>
    public string YouTubePluginBaseUrl { get; set; } = "http://127.0.0.1:8096";

    /// <summary>
    /// Gets or sets the playback mode for YouTube Fan-Dubs ("Hybrid", "Standalone", or "AudioMux").
    /// Hybrid muxes YouTube audio onto Consumet video when durations match within 5s, otherwise plays YouTube video+audio directly.
    /// </summary>
    public string YouTubeFanDubMode { get; set; } = "Hybrid";

    /// <summary>
    /// Gets or sets a value indicating whether automatic YouTube search fallback is enabled when no playlist override matches.
    /// </summary>
    public bool EnableYouTubeFanDubAutoSearch { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether the next series episode should be automatically prefetched and cached after the current episode finishes remuxing.
    /// </summary>
    public bool EnableNextEpisodePrefetch { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether active Jellyfin sessions should transparently auto-switch
    /// to the completed seekable MKV file (preserving playback position) once background remuxing finishes.
    /// </summary>
    public bool AutoSwitchToCachedStream { get; set; } = true;

    /// <summary>
    /// Gets or sets Show=PlaylistId overrides (semicolon or newline separated) for YouTube English fan-dubs.
    /// Pre-seeded with verified playlists from @AnimationDubVerseEnglish.
    /// </summary>
    public string YouTubeFanDubPlaylists { get; set; } =
        "The King's Avatar=PLJU4ytgrNzdg;" +
        "Quanzhi Gaoshou=PLJU4ytgrNzdg;" +
        "Fox Spirit Matchmaker=PLBxOcRnxRNdI;" +
        "Huyao Xiaohongniang=PLBxOcRnxRNdI;" +
        "Versatile Mage=PLflNngkJjkkM;" +
        "Quanzhi Fashi=PLflNngkJjkkM;" +
        "Battle Through the Heavens=PLGBRWxoMoNQc;" +
        "Doupo Cangqiong=PLGBRWxoMoNQc;" +
        "Martial Universe=PLc0PsNPTZhXs;" +
        "Wu Dong Qian Kun=PLc0PsNPTZhXs";

    /// <summary>
    /// Gets or sets the backoff window (minutes) when Seerr cannot be reached.
    /// </summary>
    public int SeerrBackoffMinutes { get; set; } = 5;

    /// <summary>
    /// Gets or sets the negative-cache duration (minutes) for direct hosts failing health probes.
    /// </summary>
    public int DirectHostNegativeCacheMinutes { get; set; } = 15;

    /// <summary>
    /// Clones this configuration.
    /// </summary>
    /// <returns>A memberwise clone of this configuration.</returns>
    internal PluginConfiguration Clone() => (PluginConfiguration)MemberwiseClone();
}
