using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.StreamHub.Configuration;

/// <summary>
/// Universal configuration settings for Anime Kai &amp; Fan-Edits plugin.
/// Supports multi-provider synchronization for Re:Zero Perfect Run, One Pace, Naruto Kai, Bleach Kai, and Consumet HLS Gateway.
/// </summary>
public partial class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the Mediathek provider configuration (ARD, ZDF, ORF, SRF, KiKA, ARTE, 3sat).
    /// </summary>
    public Providers.Mediathek.Configuration.PluginConfiguration Mediathek { get; set; } = new();

    /// <summary>
    /// Gets or sets the AI Semantic Search &amp; Natural-Language Discovery configuration.
    /// </summary>
    public Features.AiSearch.Configuration.PluginConfiguration AiSearch { get; set; } = new();

    /// <summary>
    /// Gets or sets the direct streaming channels, lossless music, playlist import, and OpenSubsonic configuration.
    /// </summary>
    public Features.Streaming.Configuration.StreamingConfiguration Streaming { get; set; } = new();
    // ==========================================
    // Global & Storage Settings
    // ==========================================

    /// <summary>
    /// Gets or sets an optional manual dedicated storage path where .strm and .nfo files are physically stored
    /// (e.g. /data/animekai on fast local SSD). Leave blank (default) for dynamic auto-detection.
    /// </summary>
    public string DedicatedStoragePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the public Jellyfin base URL used in generated .strm files for remuxed endpoints (e.g. https://jellyfin.example.com).
    /// Leave blank to write upstream HLS URLs directly.
    /// </summary>
    public string PublicServerUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the database backend ("Auto", "SQLite", or "Postgres").
    /// Defaults to "Auto" (uses Postgres when PostgresConnectionString is set, otherwise SQLite).
    /// </summary>
    public string StorageBackend { get; set; } = "Auto";

    /// <summary>
    /// Gets or sets the optional PostgreSQL connection string for Mediathek history/state storage.
    /// </summary>
    public string PostgresConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the dedicated anime storage root (e.g. /data/animekai)
    /// should be automatically registered as a media path in Jellyfin's primary TV library ("Serien").
    /// Eliminates the need for symlinks and MergerFS cross-filesystem overhead.
    /// </summary>
    public bool AutoRegisterLibraryPath { get; set; } = true;

    /// <summary>
    /// Gets or sets the global default target TV library root folder (e.g. /data/tv on Google Drive / MergerFS pool)
    /// where all active providers create show directories. Leave blank to use dedicated storage path.
    /// </summary>
    public string DefaultTargetLibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether legacy symlinks into TV library are enabled.
    /// Defaults to false in favor of direct dedicated library storage.
    /// </summary>
    public bool EnableSymlink { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether automated background synchronization is enabled.
    /// </summary>
    public bool EnableAutoSync { get; set; } = true;

    /// <summary>
    /// Gets or sets the synchronization interval in hours.
    /// </summary>
    public int SyncIntervalHours { get; set; } = 12;

    /// <summary>
    /// Gets or sets the UTC timestamp of the last successful synchronization.
    /// </summary>
    public DateTime? LastSyncUtc { get; set; }

    /// <summary>
    /// Gets or sets the status message of the last sync run.
    /// </summary>
    public string LastSyncStatus { get; set; } = "Not yet synchronized";

    /// <summary>
    /// Gets or sets the total count of currently synchronized episodes across all active providers.
    /// </summary>
    public int TotalSyncedEpisodes { get; set; } = 0;

    /// <summary>
    /// Gets or sets a value indicating whether all qualities should be exposed in Jellyfin's version selector.
    /// </summary>
    public bool OfferAllQualitiesInPlayer { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether opposite-mode generated .strm pointers should be removed after an MP4 is downloaded.
    /// </summary>
    public bool CleanOppositeModeFiles { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the external Anime Multi Source plugin (webbster64/jellyfin-plugin-AnimeMultiSource)
    /// should be used as primary metadata provider when installed, keeping AnimeKai's built-in metadata as secondary fallback.
    /// </summary>
    public bool PreferAnimeMultiSource { get; set; } = true;

    // ==========================================
    // Provider 1: Re:Zero - The Perfect Run
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether Re:Zero - The Perfect Run integration is enabled.
    /// Default is false (user explicitly enables in dashboard).
    /// </summary>
    public bool EnableRezero { get; set; } = false;

    /// <summary>
    /// Gets or sets the Re:Zero integration mode ("SpecialSeason" or "StandaloneSeries").
    /// </summary>
    public string IntegrationMode { get; set; } = "SpecialSeason";

    /// <summary>
    /// Gets or sets the series matching strategy ("AutoDetect" or "CustomPath").
    /// </summary>
    public string MatchingStrategy { get; set; } = "AutoDetect";

    /// <summary>
    /// Gets or sets a custom series path. When empty, automatically searches for Re:Zero in TV libraries.
    /// </summary>
    public string TargetSeriesPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the target library folder for standalone series mode.
    /// </summary>
    public string StandaloneLibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the standalone series title (default: "Re:Zero - The Perfect Run").
    /// </summary>
    public string StandaloneSeriesTitle { get; set; } = "Re:Zero - The Perfect Run";

    /// <summary>
    /// Gets or sets the season number for the Perfect Run release (default: 0 for Specials).
    /// </summary>
    public int SeasonNumber { get; set; } = 0;

    /// <summary>
    /// Gets or sets the folder name for the season (default: "Season 00").
    /// </summary>
    public string SeasonFolder { get; set; } = "Season 00";

    /// <summary>
    /// Gets or sets a value indicating whether multi-version files (qualities &amp; language variants) should be generated.
    /// </summary>
    public bool EnableMultiVersionFiles { get; set; } = false;

    /// <summary>
    /// Gets or sets the preferred language for audio ("jp", "en", or "both").
    /// </summary>
    public string PreferredLanguage { get; set; } = "both";

    /// <summary>
    /// Gets or sets the preferred caption mode ("clean", "cc", or "both").
    /// </summary>
    public string PreferredCaptions { get; set; } = "both";

    /// <summary>
    /// Gets or sets the preferred video resolution ("1080p", "720p", "480p").
    /// </summary>
    public string PreferredQuality { get; set; } = "1080p";

    private string _streamFormat = "direct_mp4";

    /// <summary>
    /// Gets or sets the stream format ("direct_mp4" [Default, direct seekable 1080p MP4], "hls_auto" [Adaptive bitrate master], or "hls_direct").
    /// </summary>
    public string StreamFormat
    {
        get => string.Equals(_streamFormat, "hls_direct", StringComparison.OrdinalIgnoreCase) ? "direct_mp4" : _streamFormat;
        set => _streamFormat = string.IsNullOrWhiteSpace(value) || string.Equals(value, "hls_direct", StringComparison.OrdinalIgnoreCase) ? "direct_mp4" : value;
    }

    /// <summary>
    /// Gets or sets the API base URL.
    /// </summary>
    public string ApiBaseUrl { get; set; } = "https://rezeroperfect.run/";

    /// <summary>
    /// Gets or sets the HLS CDN base URL.
    /// </summary>
    public string HlsBaseUrl { get; set; } = "https://media.rezeroperfect.run/HLS/";

    /// <summary>
    /// Gets or sets the Direct MP4 downloads base URL.
    /// </summary>
    public string DownloadsBaseUrl { get; set; } = "https://media.rezeroperfect.run/downloads/";

    /// <summary>
    /// Gets or sets the Torrents CDN base URL (HTTP metadata only, zero P2P).
    /// </summary>
    public string TorrentsBaseUrl { get; set; } = "https://media.rezeroperfect.run/torrents/";

    /// <summary>
    /// Gets or sets the synchronization mode ("Stream" [Default] or "Download").
    /// </summary>
    public string SyncMode { get; set; } = "Stream";

    /// <summary>
    /// Gets or sets the maximum number of new MP4 downloads per sync run in Download mode (0 = unlimited).
    /// </summary>
    public int MaxDownloadsPerRun { get; set; } = 0;

    /// <summary>
    /// Gets or sets a value indicating whether already-downloaded MP4 files matching remote size should be skipped.
    /// </summary>
    public bool SkipExistingDownloads { get; set; } = true;

    /// <summary>
    /// Gets or sets the identifier of the last processed release update.
    /// </summary>
    public string LastUpdateGuid { get; set; } = string.Empty;

    // ==========================================
    // Provider 2: One Pace (onepace.net)
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether One Pace integration is enabled.
    /// Default is false.
    /// </summary>
    public bool EnableOnePace { get; set; } = false;

    /// <summary>
    /// Gets or sets the One Pace integration mode ("StandaloneSeries" [Default] or "SpecialSeason").
    /// </summary>
    public string OnePaceIntegrationMode { get; set; } = "StandaloneSeries";

    /// <summary>
    /// Gets or sets a custom series directory for One Pace. Leave empty to auto-detect anime library folder.
    /// </summary>
    public string OnePaceTargetLibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the preferred language for One Pace ("sub" [Japanese + English Subs], "dub" [English Dub], "dub_cc" [English Dub + CC]).
    /// </summary>
    public string OnePaceLanguage { get; set; } = "sub";

    /// <summary>
    /// Gets or sets the preferred video resolution for One Pace (1080, 720, 480).
    /// </summary>
    public int OnePacePreferredQuality { get; set; } = 1080;

    /// <summary>
    /// Gets or sets a value indicating whether Extended Cuts should be preferred when available.
    /// </summary>
    public bool OnePacePreferExtendedCut { get; set; } = true;

    /// <summary>
    /// Gets or sets an optional Pixeldrain API Key for higher bandwidth limits.
    /// </summary>
    public string OnePacePixeldrainApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the One Pace watch catalog URL.
    /// </summary>
    public string OnePaceWatchPageUrl { get; set; } = "https://onepace.net/en/watch";

    // ==========================================
    // Provider 3: Naruto Kai
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether Naruto Kai integration is enabled.
    /// Default is false.
    /// </summary>
    public bool EnableNarutoKai { get; set; } = false;

    /// <summary>
    /// Gets or sets the Naruto Kai integration mode ("StandaloneSeries" [Default] or "SpecialSeason").
    /// </summary>
    public string NarutoKaiIntegrationMode { get; set; } = "StandaloneSeries";

    /// <summary>
    /// Gets or sets a custom directory for Naruto Kai. Leave empty to auto-detect anime library folder.
    /// </summary>
    public string NarutoKaiTargetLibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the preferred audio language for Naruto Kai ("sub" or "dub").
    /// </summary>
    public string NarutoKaiLanguage { get; set; } = "sub";

    /// <summary>
    /// Gets or sets an optional custom base URL for Naruto Kai episodes (e.g. https://mycdn.example.com/narutokai/).
    /// </summary>
    public string NarutoKaiBaseStreamUrl { get; set; } = string.Empty;

    // ==========================================
    // Provider 4: Bleach Kai
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether Bleach Kai integration is enabled.
    /// Default is false.
    /// </summary>
    public bool EnableBleachKai { get; set; } = false;

    /// <summary>
    /// Gets or sets the Bleach Kai integration mode ("StandaloneSeries" [Default] or "SpecialSeason").
    /// </summary>
    public string BleachKaiIntegrationMode { get; set; } = "StandaloneSeries";

    /// <summary>
    /// Gets or sets a custom directory for Bleach Kai. Leave empty to auto-detect anime library folder.
    /// </summary>
    public string BleachKaiTargetLibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the preferred audio language for Bleach Kai ("sub" or "dub").
    /// </summary>
    public string BleachKaiLanguage { get; set; } = "sub";

    /// <summary>
    /// Gets or sets an optional custom base URL for Bleach Kai episodes (e.g. https://mycdn.example.com/bleachkai/).
    /// </summary>
    public string BleachKaiBaseStreamUrl { get; set; } = string.Empty;

    // ==========================================
    // Provider 5: Consumet / AniCli HLS Gateway
    // ==========================================

    /// <summary>
    /// Gets or sets a value indicating whether Consumet HLS Gateway is enabled.
    /// Default is false.
    /// </summary>
    public bool EnableConsumet { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether native zero-proxy Direct Anime/Film sources are preferred over Consumet for Seerr/*Arr requests (default: true).
    /// </summary>
    public bool PreferNativeDirectOverConsumet { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether AniSkip/HiAnime intro and outro markers are also written as Jellyfin timeline chapters (default: true).
    /// </summary>
    public bool WriteMediaSegmentChapters { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether trailing anime outro segments are extended to EOF to cover EN/dub translation credits when no preview follows (default: true).
    /// </summary>
    public bool ExtendAnimeOutroToEof { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum tail gap in seconds between the detected outro end and EOF that will be absorbed into the outro segment (default: 90, clamped 0..300).
    /// </summary>
    public int AnimeOutroTailExtensionSeconds { get; set; } = 90;

    /// <summary>
    /// Gets or sets a value indicating whether short trailing episode regions (&lt;= <see cref="ShortTrailingOutroMaxSeconds"/> seconds,
    /// e.g. brief post-outro previews or trailing gaps at EOF) are absorbed into or treated as Outro segments so auto-skip can advance cleanly (default: false, opt-in).
    /// </summary>
    public bool TreatShortTrailingRegionsAsOutro { get; set; } = false;

    /// <summary>
    /// Gets or sets the maximum duration in seconds for a trailing episode region or preview at EOF to be treated as Outro when
    /// <see cref="TreatShortTrailingRegionsAsOutro"/> is enabled (default: 5, clamped 1..30).
    /// </summary>
    public int ShortTrailingOutroMaxSeconds { get; set; } = 5;
}


internal static class PluginConfigurationDefaults
{
    internal static bool PreferAnimeMultiSource(PluginConfiguration? cfg) => cfg?.PreferAnimeMultiSource ?? true;
}
