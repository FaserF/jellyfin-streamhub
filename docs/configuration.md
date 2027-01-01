# Configuration Reference

All settings are managed via **Jellyfin Dashboard → Plugins → StreamHub** and stored in `Jellyfin.Plugin.StreamHub.xml`.

---

## Global & Storage Settings

| Setting | Type | Default | Description |
|---|---|---|---|
| `DedicatedStoragePath` | `string` | `""` | Root directory for physical `.strm` / `.nfo` files (blank = auto-detect). |
| `PublicServerUrl` | `string` | `""` | Public Jellyfin base URL used to rewrite `.strm` links to seekable MKV remux endpoints. |
| `AutoRegisterLibraryPath` | `bool` | `true` | Automatically registers managed storage paths with Jellyfin libraries. |
| `DefaultTargetLibraryPath` | `string` | `""` | Fallback TV library path when a provider-specific path is blank. |
| `EnableSymlink` | `bool` | `false` | Stores `.strm`/`.nfo` on fast local NVMe/SSD and symlinks into library folders. |
| `EnableAutoSync` | `bool` | `true` | Runs the scheduled background sync task automatically. |
| `SyncIntervalHours` | `int` | `12` | Interval between background sync runs (`1–168` hours). |
| `OfferAllQualitiesInPlayer` | `bool` | `true` | Injects alternate streams (HLS, dubs, clean subs) into Jellyfin's player version menu. |
| `CleanOppositeModeFiles` | `bool` | `true` | Removes `.strm` when switching to `Download` mode (and vice versa). |
| `PreferAnimeMultiSource` | `bool` | `true` | Prefers multi-source metadata/streams when available. |
| `EnableNextEpisodePrefetch` | `bool` | `true` | Pre-warms the next episode's HLS manifest during playback for instant transitions. |

---

## Re:Zero - The Perfect Run

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableRezero` | `bool` | `false` | Enables Re:Zero - The Perfect Run synchronization. |
| `IntegrationMode` | `string` | `"SpecialSeason"` | `"SpecialSeason"` (`Season 00` in existing show) or `"StandaloneSeries"`. |
| `MatchingStrategy` | `string` | `"AutoDetect"` | How to locate an existing *Re:Zero* folder (`"AutoDetect"` or `"ManualPath"`). |
| `TargetSeriesPath` | `string` | `""` | Explicit path to existing *Re:Zero* folder (used in `SpecialSeason` mode). |
| `StandaloneLibraryPath` | `string` | `""` | Target library folder for `StandaloneSeries` mode. |
| `StandaloneSeriesTitle` | `string` | `"Re:Zero - The Perfect Run"` | Display title for standalone series folder. |
| `SeasonNumber` | `int` | `0` | Target season number (`0` = Specials). |
| `SeasonFolder` | `string` | `"Season 00"` | Target season subfolder name. |
| `EnableMultiVersionFiles` | `bool` | `true` | Creates paired multi-version files for selected languages/captions. |
| `PreferredLanguage` | `string` | `"both"` | `"jp"`, `"en"`, or `"both"`. |
| `PreferredCaptions` | `string` | `"both"` | `"cc"` (hardsubs), `"clean"`, or `"both"`. |
| `PreferredQuality` | `string` | `"1080p"` | Preferred video quality. |
| `SyncMode` | `string` | `"Stream"` | `"Stream"` (`.strm`) or `"Download"` (HTTPS MP4). |
| `MaxDownloadsPerRun` | `int` | `0` | Max MP4 downloads per sync run (`0` = unlimited). |
| `SkipExistingDownloads` | `bool` | `true` | Skips already-downloaded MP4 files. |
| `ApiBaseUrl` / `HlsBaseUrl` / `DownloadsBaseUrl` / `TorrentsBaseUrl` | `string` | `https://rezeroperfect.run/...` | Upstream endpoint URLs (advanced override). |

---

## One Pace, Naruto Kai & Bleach Kai

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableOnePace` | `bool` | `false` | Enables One Pace synchronization. |
| `OnePaceIntegrationMode` | `string` | `"StandaloneSeries"` | `"StandaloneSeries"` or `"SpecialSeason"`. |
| `OnePaceTargetLibraryPath` | `string` | `""` | Target library folder (blank = auto-detect). |
| `OnePaceLanguage` | `string` | `"sub"` | `"sub"` or `"dub"`. |
| `OnePacePreferredQuality` | `int` | `1080` | `1080` or `720`. |
| `OnePacePreferExtendedCut` | `bool` | `true` | Prefers extended arc cuts where available. |
| `OnePacePixeldrainApiKey` | `string` | `""` | Optional Pixeldrain Pro API key for higher rate limits. |
| `OnePaceWatchPageUrl` | `string` | `"https://onepace.net/en/watch"` | Upstream One Pace catalog URL. |
| `EnableNarutoKai` | `bool` | `false` | Enables 72-volume Naruto Kai synchronization (TVDB `78857`). |
| `NarutoKaiIntegrationMode` | `string` | `"StandaloneSeries"` | `"StandaloneSeries"` or `"SpecialSeason"`. |
| `NarutoKaiTargetLibraryPath` | `string` | `""` | Target library folder. |
| `NarutoKaiLanguage` | `string` | `"sub"` | `"sub"` or `"dub"`. |
| `NarutoKaiBaseStreamUrl` | `string` | `""` | Optional custom HTTPS base URL override. |
| `EnableBleachKai` | `bool` | `false` | Enables 36-volume Bleach Kai synchronization (TVDB `74796`). |
| `BleachKaiIntegrationMode` | `string` | `"StandaloneSeries"` | `"StandaloneSeries"` or `"SpecialSeason"`. |
| `BleachKaiTargetLibraryPath` | `string` | `""` | Target library folder. |
| `BleachKaiLanguage` | `string` | `"sub"` | `"sub"` or `"dub"`. |
| `BleachKaiBaseStreamUrl` | `string` | `""` | Optional custom HTTPS base URL override. |

---

## Consumet HLS Gateway

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableConsumet` | `bool` | `false` | Enables on-demand anime syncing via `consumet-proxy`. |
| `ConsumetIntegrationMode` | `string` | `"DedicatedLibrary"` | `"DedicatedLibrary"` or `"Integrated"`. |
| `ConsumetApiUrl` | `string` | `"http://consumet-proxy:3000"` | Base URL of the self-hosted `consumet-proxy` container. |
| `ConsumetProvider` | `string` | `"hianime"` | Upstream scraper (`"hianime"`, `"zoro"`, `"animepahe"`). |
| `ConsumetTargetLibraryPath` | `string` | `""` | Optional target folder override. |
| `ConsumetSubscribedShows` | `string` | `""` | Comma-separated anime slugs permanently subscribed & pinned. |
| `ConsumetPreferredAudio` | `string` | `"dub"` | Default audio track (`"dub"` or `"sub"`). |
| `ConsumetEnableSubtitlesByDefault` | `bool` | `false` | Marks non-forced WebVTT subtitles as default when `true`. |
| `EnableConsumetTrending` | `bool` | `false` | Auto-syncs rotating trending/popular anime feeds. |
| `ConsumetTrendingFeed` | `string` | `"top-airing"` | `"top-airing"`, `"trending"`, `"most-popular"`, or `"most-favorite"`. |
| `ConsumetTrendingLimit` | `int` | `10` | Max trending titles to sync (`1–40`). |
| `ConsumetTrendingGraceDays` | `int` | `7` | Grace period before pruning dropped `.trending-managed` shows. |
| `ConsumetMaxTrendingEpisodes` | `int` | `150` | Skips trending shows exceeding this episode count (`0` = unlimited). |
| `ConsumetMaxEpisodesPerSeries` | `int` | `0` | Hard episode cap for any synced series (`0` = unlimited). |
| `ConsumetProxyApiKey` | `string` | `""` | Shared secret sent as `X-Proxy-Api-Key` to `consumet-proxy`. |
| `StreamSigningSecret` | `string` | `""` | HMAC-SHA256 signing key for expiring `.strm` stream URLs. |

---

## Non-Anime Movies & TV

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableMoviesProvider` | `bool` | `false` | Enables non-anime Movie `.strm` provisioning. |
| `EnableTvProvider` | `bool` | `false` | Enables non-anime TV Show `.strm` provisioning. |
| `MovieProvidersPriority` | `string` | `"flixhq,sflix,himovies,goku,dramacool"` | Comma-separated fallback priority order. |
| `MoviesStoragePath` | `string` | `"/data/streams/movies"` | Output folder for non-anime movie `.strm`/`.nfo` files. |
| `TvStoragePath` | `string` | `"/data/streams/tv"` | Output folder for non-anime TV `.strm`/`.nfo` files. |
| `EnableTrendingMovies` | `bool` | `false` | Auto-syncs trending movies. |
| `EnableTrendingTv` | `bool` | `false` | Auto-syncs trending TV shows. |
| `TrendingMoviesLimit` | `int` | `10` | Max trending movies to sync. |
| `TrendingTvLimit` | `int` | `10` | Max trending TV shows to sync. |

---

## Seerr & `*Arr` (Prowlarr / Sonarr / Radarr)

| Setting | Type | Default | Description |
|---|---|---|---|
| `SeerrUrl` | `string` | `""` | Seerr / Jellyseerr / Overseerr base URL (e.g. `http://jellyseerr:5055`). |
| `SeerrApiKey` | `string` | `""` | Seerr API key (`X-Api-Key`). |
| `EnableNotifications` | `bool` | `true` | Sends fulfillment notifications to Seerr when requests complete. |
| `FulfillmentMode` | `string` | `"Stream"` | Default fulfillment mode for requests. |
| `EnableArrIndexer` | `bool` | `true` | Exposes `/StreamHub/Newznab` and `/StreamHub/Sabnzbd/api`. |
| `ArrApiKey` | `string` | Auto-generated | 32-char API key for Prowlarr, Sonarr, and Radarr. |
| `ArrFulfillmentMode` | `string` | `"Strm"` | `"Strm"` (instant zero-disk) or `"MkvImport"` (remuxed `.mkv`). |
| `ArrDownloadPath` | `string` | `""` | Download directory used when `ArrFulfillmentMode` is `"MkvImport"`. |

---

## VPN & Privacy Routing

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableVpn` | `bool` | `false` | Master toggle for VPN proxy routing. |
| `VpnMode` | `string` | `"Off"` | `"Off"`, `"HttpProxy"`, `"Socks5Proxy"`, or `"KomodoOnDemand"`. |
| `VpnProxyUrl` | `string` | `""` | HTTP/SOCKS5 proxy URL exposed by the VPN container (e.g. `http://vpn-proxy:8888`). |
| `VpnRouteScope` | `string` | `"UncertainOnly"` | `"UncertainOnly"` (scrapers/streams only) or `"All"`. |
| `VpnPreferredCountry` | `string` | `"CH"` | Preferred VPN exit country code (`CH`, `NL`, `AL`, `DE`, `US`, `GB`). |
| `VpnKomodoUrl` | `string` | `""` | Optional Komodo Core URL for on-demand VPN stack startup. |
| `VpnKomodoApiKey` | `string` | `""` | Optional Komodo API Key for on-demand VPN stack startup. |
| `VpnKomodoApiSecret` | `string` | `""` | Optional Komodo API Secret for on-demand VPN stack startup. |
| `VpnKomodoStackId` | `string` | `""` | Optional Komodo Stack ID for the VPN container (e.g. `privado-exit-node`). |

---

## YouTube Fan-Dub, CloudStream & Tracker Sync

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableYouTubeFanDubFallback` | `bool` | `true` | Exposes YouTube Fan-Dubs when Consumet lacks an English dub. |
| `YouTubePluginBaseUrl` | `string` | `"http://127.0.0.1:8096"` | Jellyfin base URL hosting `Jellyfin.Plugin.YouTube`. |
| `YouTubeFanDubMode` | `string` | `"Hybrid"` | `"Hybrid"`, `"AudioMux"`, or `"Standalone"`. |
| `EnableYouTubeFanDubAutoSearch` | `bool` | `false` | Searches YouTube automatically when no playlist override exists. |
| `YouTubeFanDubPlaylists` | `string` | `"The King's Avatar=PLJU4ytgrNzdg"` | `ShowTitle=PlaylistId` mappings (one per line or semicolon-separated). |
| `EnableCloudStreamChannel` | `bool` | `false` | Enables the native Jellyfin CloudStream Channel. |
| `CloudStreamEnabledProviders` | `string` | `"hianime,flixhq,sflix,himovies,goku,dramacool"` | Enabled CloudStream providers. |
| `EnableExtractorFallback` | `bool` | `false` | Enables fallback video extractors. |
| `CloudStreamEnabledExtractors` | `string` | `""` | Optional extractor allowlist. |
| `EnableTrackerSync` | `bool` | `false` | Enables AniList / MyAnimeList / Simkl watchlist sync. |
| `AniListAccessToken` / `MyAnimeListAccessToken` / `SimklAccessToken` / `SimklClientId` | `string` | `""` | OAuth/API tokens for tracker sync. |
| `TrackerAutoSubscribe` | `bool` | `false` | Automatically subscribes tracked watchlist anime in Consumet. |
| `EnableOnDemandDownload` | `bool` | `false` | Enables on-demand local remux downloads. |
| `OnDemandDownloadPath` | `string` | `""` | Output path for on-demand downloads. |

---

## Optional Isolated Misc Module (`Z-Misc`)

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableMiscModule` | `bool` | `false` | Master toggle for the isolated Misc module. |
| `MiscLibraryName` | `string` | `"Z-Misc"` | Dedicated Jellyfin library name. |
| `MiscStoragePath` | `string` | `"/data/z-misc"` | Output path for `.strm` and `.nfo` files. |
| `MiscItemTag` | `string` | `"hidden-user"` | Tag applied to every item and added to non-allowed users' `BlockedTags`. |
| `MiscAllowedUsernames` | `string` | `"Fabian"` | Comma-separated Jellyfin usernames allowed to access the library. |
| `MiscTestModeMaxOneItem` | `bool` | `true` | Caps total synced items to 1 for initial testing. |
| `EnableEporner` / `EnableRedTube` / `EnablePornhub` / `EnableHentai` | `bool` | `false` | Individual direct JSON API provider toggles. |
| `MiscAdFreeFiltering` | `bool` | `true` | Filters ad-network URLs and strips HLS ad segments. |
| `MiscDisguiseMetadata` | `bool` | `false` | Replaces explicit titles, plots, and covers with neutral, uniquely identifiable placeholders. |
| `MiscSyncTopRecommendations` | `bool` | `false` | Optionally syncs top/trending items from enabled providers. |

---

## Direct Streaming, Music & OpenSubsonic (`Streaming.*`)

- `Streaming.EnableStreamingChannels` (`bool`, default `false`): Master toggle for Anime, Movies & TV, Music, and Hub channels.
- `Streaming.AllowedUserIds` (`string[]`): Jellyfin user GUIDs permitted to access direct channels, online search, `/StreamHub/Import`, and `/StreamHub/rest`.
- `Streaming.StreamingNavigationMode` (`string`, default `"Channels"`): `"Channels"`, `"Hub"`, or `"Both"`.
- `Streaming.TmdbApiKey` (`string`): TMDB API key or Read Access Token for Movies & TV direct channel.
- `Streaming.FilmMaxHeight` (`int`, default `0`): Maximum resolution cap (`0` = 4K/unlimited, `1080`, `720`).
- `Streaming.FilmPreferH264` (`bool`, default `true`): Prefer H.264 streams first to avoid transcoding.
- `Streaming.MusicCacheMb` (`int`, default `4096`): On-disk FLAC song cache limit in MB (`0` disables caching).
- `Streaming.EnablePlaylistImport` (`bool`, default `false`): Enables `/StreamHub/Import` and playlist URL search import.
- `Streaming.EnableSubsonic` (`bool`, default `false`): Enables OpenSubsonic API at `/StreamHub/rest` with per-user app passwords.

---

## Personalized Recommendations (AI, Seerr & Per-User)

Managed in **Dashboard → Plugins → StreamHub → Recommendations** (global settings) and **Tools & Recommendations** (per-user controls). All 38 `PluginConfiguration` properties are listed below.

### Engine & AI (OmniRoute + Seerr)

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableAiRecommendations` | `bool` | `true` | Enables optional OmniRoute AI synthesis; falls back to whole-history TMDb/Seerr discovery when disabled or unreachable. |
| `RecommendationIncludeTrendingContext` | `bool` | `true` | Feeds current trending / top-airing context into recommendation scoring. |
| `RecommendationIncludeTmdbSimilar` | `bool` | `true` | Includes TMDb / Seerr "Similar & Discover" candidates. |
| `OmniRouteBaseUrl` | `string` | `"http://omniroute:20128/v1"` | OpenAI-compatible OmniRoute base URL. |
| `OmniRouteApiKey` | `string` | `""` | Bearer API key for OmniRoute. |
| `OmniRouteModel` | `string` | `"chat-cascade"` | Model identifier used for AI recommendation generation. |
| `RecommendationDefaultCount` | `int` | `8` | Default number of recommendations per request (`1–20`). |
| `RecommendationDefaultMediaType` | `string` | `"mix_all"` | Default scope: `"mix_all"`, `"movies"`, `"series"`, `"anime_mix"`, `"anime_series"`, or `"anime_movies"`. |
| `RecommendationDefaultLanguage` | `string` | `"en_dub"` | Default audio preference: `"en_dub"`, `"de_dub"`, `"sub"`, or `"any"`. |

### Quality Filters & Ratios

| Setting | Type | Default | Description |
|---|---|---|---|
| `RecommendationMinRating` | `double` | `7.0` | Minimum community rating (`0–10`). Movies also apply a soft quality curve (`<7.2` penalty, `>=7.5` bonus). |
| `RecommendationMinVoteCount` | `int` | `100` | Minimum vote count required for TMDb/Seerr candidates. |
| `RecommendationMinYear` | `int` | `0` | Minimum release year (`0` = no minimum). |
| `RecommendationMaxYear` | `int` | `0` | Maximum release year (`0` = no maximum). |
| `RecommendationMaxRuntimeMinutes` | `int` | `0` | Maximum runtime in minutes (`0` = unlimited). |
| `RecommendationDefaultMinEpisodes` | `int` | `24` | Global hard floor for AI/query prompts (distinct from the per-user soft boost below). |
| `RecommendationSeriesRatioPct` | `int` | `-1` | Target series vs. movie % (`-1` = proportional auto from watch history, `0–100` = explicit). |
| `RecommendationAnimeRatioPct` | `int` | `-1` | Target anime vs. live-action % (`-1` = proportional auto; `<2%` watched → `0` anime picks, `0–100` = explicit). |

### Library Scope & Local-Only Picks

| Setting | Type | Default | Description |
|---|---|---|---|
| `RecommendationIncludedLibraries` | `string` | `""` | Optional comma-separated library allowlist for taste analysis (overrides exclusions). |
| `RecommendationExcludedLibraries` | `string` | `"Emby,YouTube,Mediathek,TV-Mediathek,Live TV,Bücher,Sammlungen"` | Library name substrings excluded from taste analysis. |
| `RecommendationDedupLibraries` | `string` | `"Emby,AnimeKai,Serien,Filme"` | Libraries checked for ownership and watch-history deduplication. |
| `RecommendationDefaultLocalOnly` | `bool` | `false` | When `true`, requests without an explicit source only recommend unwatched local items. |
| `RecommendationLocalIncludedLibraries` | `string` | `""` | Optional comma-separated allowlist for local-only recommendations. |
| `RecommendationLocalExcludedLibraries` | `string` | `"Emby,YouTube,Mediathek,TV-Mediathek,Live TV,Bücher,Sammlungen"` | Library name substrings excluded from local-only recommendations. |

### Exclusions & Streaming Providers

| Setting | Type | Default | Description |
|---|---|---|---|
| `RecommendationExcludedGenres` | `string` | `""` | Comma-separated genre names to exclude (e.g. `"Reality,Talk,News"`). |
| `RecommendationExcludedLanguages` | `string` | `""` | Comma-separated ISO-639-1 original language codes to exclude (e.g. `"hi,ta,te"`). |
| `RecommendationExcludedTags` | `string` | `""` | Case-insensitive item tags excluded from taste analysis and picks (combined with `MiscItemTag`). |
| `RecommendationExcludeInProgress` | `bool` | `true` | Excludes titles already in progress (`>1` episode watched counts as started). |
| `RecommendationExcludeSyncExclusions` | `bool` | `true` | Opt-out: automatically excludes titles already excluded by Emby, StreamHub Consumet, or Newsletter sync. |
| `RecommendationEnableEarlyDropPenalty` | `bool` | `true` | Applies negative genre and franchise penalties for early-dropped titles. |
| `RecommendationSubscribedStreamingProviders` | `string` | `""` | Comma-separated DE flatrate providers already subscribed (e.g. `"Disney+,Amazon Prime Video"`). |
| `RecommendationStreamingProviderPolicy` | `string` | `"badge_only"` | Action for subscribed providers: `"badge_only"`, `"demote"` (`-3.5`), or `"exclude"`. |

### Auto-Provisioning Schedule

| Setting | Type | Default | Description |
|---|---|---|---|
| `EnableAutoRecommendProvisioning` | `bool` | `false` | Enables scheduled auto-provisioning of top recommendations. |
| `AutoRecommendDryRun` | `bool` | `false` | Logs selected candidates without submitting Seerr/internal requests. |
| `AutoRecommendDeliveryMode` | `string` | `"auto"` | `"auto"` (anime → internal `.strm`, live-action → Seerr), `"seerr"`, `"internal"`, or `"both"`. |
| `AutoRecommendCount` | `int` | `5` | Number of titles to auto-provision per scheduled run (`1–20`). |
| `AutoRecommendIntervalHours` | `int` | `24` | Interval for the auto-recommendation scheduled task (`1–168` hours). |
| `AutoRecommendTargetUserIds` | `string` | `""` | Comma-separated Jellyfin user GUIDs (`"*"` = all users, blank = primary user). |
| `AutoRecommendTargetUserId` | `string` | `""` | *Deprecated* singular fallback GUID kept for backwards compatibility; use `AutoRecommendTargetUserIds`. |

### Per-User Preference & Dismissal Files

Stored under Jellyfin's plugin configuration directory:

- `streamhub_recommendation_preferences.json`: per-user `PreferLongerSeries` (`bool`) and `PreferredMinEpisodes` (`int`, e.g. `13`) plus selected library scopes.
- `animekai_recommendation_dismissals.json`: per-user list of titles with `Reason`:
  - `already_seen`: excluded from recommendations **and** used as an external taste seed.
  - `not_interested`: excluded from future recommendations.
  - `excluded_franchise`: accent-folded franchise matcher blocking all related entries.

### Configuration Examples

- **Automatic anime ratio (`RecommendationAnimeRatioPct = -1`):** A viewer whose history is ~`64%` anime receives ~`3` of `5` anime picks in `mix_all`; a viewer with `<2%` anime watched receives `0` anime picks.
- **Opt-in longer-series preference (per user):** Setting `PreferLongerSeries = true` and `PreferredMinEpisodes = 13` gives a soft `+10 pt` boost to 24–100 episode shows (e.g. *Record of Ragnarok*, *Bungo Stray Dogs*) without hard-excluding strong 12-episode shows (e.g. *High-Rise Invasion*). By contrast, global `RecommendationDefaultMinEpisodes` acts as a hard floor for AI/query prompts.
- **External `already_seen` taste seeds:** Adding titles watched outside Jellyfin (e.g. *Wistoria: Wand and Sword*, *So I'm a Spider, So What?*) with reason `already_seen` prevents them from being re-recommended while seeding similar fantasy/isekai recommendations (e.g. *The Asterisk War*).
- **Permanent `excluded_franchise` rules:** Adding `Dragon Ball` blocks *Dragon Ball Super*, *Super Dragon Ball Heroes*, and *Dragon Ball DAIMA*; adding `Pokemon` blocks *Pokémon Horizons*, *Pokémon Journeys*, and *Pokemon Concierge* (accent-insensitive matching).
- **In-progress threshold:** With `RecommendationExcludeInProgress = true`, only titles with **`>1` episode watched** count as started, so sampling episode 1 does not hide an otherwise unstarted series from recommendations.
