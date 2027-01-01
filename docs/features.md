# Advanced Features & REST API

---

## 1. Universal Inline `Season 00` Specials & Companion Movies Linker

`AnimeInlineSpecialsLinker` automatically places `Season 00` specials and companion anime movies chronologically inside their parent TV series seasons (just like *That Time I Got Reincarnated as a Slime* or *Rascal Does Not Dream*):

- **Chronological Placement:** Compares each special's `<aired>` date (or `<year>`) against regular episodes (`Season 01+`) and writes Jellyfin's native `<airsbefore_season>` + `<airsbefore_episode>` or `<airsafter_season>` tags.
- **Invalid Tag Repair & Fallback:** Automatically strips invalid `0` tags (such as `<airsbefore_season>0</airsbefore_season>`) and falls back to `<airsafter_season>{maxSeason}</airsafter_season>` when air dates are unavailable.
- **Companion Movie Linking:** Detects movies in `animekai/movies` whose title matches a parent TV series and links them into the series' `Season 00` as `.strm` + `.nfo` with inline placement.
- **Requirement in Jellyfin:** Enable **Dashboard → Libraries → Display → Display specials within seasons they aired in** (`DisplaySpecialsWithinSeasons = true`).

---

## 2. Intro / Outro / Recap Segments & Timeline Chapters

`AnimeMediaSegmentProvider` integrates directly with Jellyfin's native `IMediaSegmentProvider` and `IChapterRepository`:

- **Universal Episode Coverage:** Supports both `.strm` episodes and local/cloud `.mkv`/`.mp4` episodes.
- **3-Tier Resolution:**
  1. Local `.nfo` `<intro>` / `<outro>` markers (e.g. *Re:Zero - The Perfect Run*).
  2. **AniSkip v2 API** (`op`, `ed`, `mixed-op`, `mixed-ed`, `recap`) using `Series.ProviderIds` (`Mal`/`MyAnimeList`) or scored AniList lookup, with built-in `429` rate-limit backoff.
  3. **Consumet / MegaPlay Fallback** on `.strm` files whenever either `Intro` or `Outro` is still missing.
- **Automatic Timeline Chapters:** Generates `Prologue`, `Opening / Intro`, `Episode`, `Recap`, and `Ending / Outro` chapters for `.strm` files and for `.mkv`/`.mp4` files that lack embedded chapters (never overwriting existing MKV chapters).
- **Opt-In Short Trailing Regions as Outro:** When `TreatShortTrailingRegionsAsOutro` is enabled (default `false`), trailing episode regions or brief post-outro previews of `ShortTrailingOutroMaxSeconds` (default `5`s, range `1–30`) or less at EOF are absorbed into or converted to `Outro` segments across all TV & Anime episodes (including Intro Skipper / TheIntroDB responses on `GET /MediaSegments/{itemId}`), so auto-skip advances cleanly.

---

## 3. Multi-Source Metadata Enrichment & Anti-Poisoning

- **Scored AniList Search:** Queries AniList `Page` results and scores candidates by title similarity and format (`TV` vs `MOVIE`), populating `<year>`, `<runtime>`, `<plot>`, and external IDs.
- **TVMaze & Jikan Fallback:** Automatically fills missing episode titles and plots when Consumet/HiAnime only returns generic placeholders (`Episode 1`, `"Streamed via..."`).
- **Poisoned ID Guard:** Drops crowdsourced `ani.zip` `themoviedb_id` values on TV series when authoritative `tvdbId` + `imdbId` are already present, preventing mismatched TMDB entries.
- **Duplicate & Real-File Protection:** Never creates a `.strm` if a real `.mkv`/`.mp4` already exists for the same `SxxEyy`, and automatically cleans duplicate episode files.

---

## 4. Cloud / Rclone → `.strm` Migration

Reclaim storage on `rclone` or remote mounts by migrating eligible anime series and movies to verified StreamHub `.strm` pointers:

- **Dry-Run (`POST /StreamHub/Migration/DryRun`):** Scans a source root, compares resolution and audio languages against StreamHub's anime catalog, flags `2160p`/`4K`, `Remux`, lossless audio (`DTS-HD`, `TrueHD`, `FLAC`), or German/English dub advantages as `WarnBetterQuality` (skipped by default), and returns a `PlanId` with zero filesystem changes.
- **Report (`GET /StreamHub/Migration/Report`):** Inspect the most recent migration dry-run or execution report.
- **Consumet → Direct (`POST /StreamHub/Migration/ConsumetToDirect?dryRun=true`):** Migrates legacy Consumet `.strm` entries to direct streaming endpoints.
- **Audit Direct `.strm`s (`POST /StreamHub/Migration/AuditDirectStrms?dryRun=true`):** Audits and repairs broken or outdated direct `.strm` pointers.
- **Confirmed Execution (`POST /StreamHub/Migration/Execute`):** Requires `planId` and `confirmDelete: true` (plus optional `overrideKeys`). Verifies stream reachability on `consumet-proxy` before deleting any source file.

---

## 5. REST API Reference

Primary endpoints live under `/StreamHub/*` (legacy `/AnimeKai/*` and `/Rezero/*` routes remain registered as backwards-compatibility aliases):

| Method & Path | Description |
|---|---|
| `GET /StreamHub/Status` | Overall plugin health, active providers, and synced episode counts. |
| `GET /StreamHub/Providers` | Registered stream providers and their current state. |
| `POST /StreamHub/Sync?provider=...` | Triggers immediate synchronization (all providers or a specific ID). |
| `GET /StreamHub/Updates` | Live upstream changelogs. |
| `GET /StreamHub/Discover?query=...` | Anime discovery/search via Seerr or Jikan v4 fallback. |
| `POST /StreamHub/Request` | Submits an anime request (returns `Syncing` immediately; fulfills in background). |
| `GET /StreamHub/Requests` | Lists tracked user requests and their current status. |
| `GET /StreamHub/Newznab` | Newznab XML/JSON indexer endpoint for Prowlarr/Sonarr/Radarr. |
| `GET /StreamHub/Sabnzbd/api` | SABnzbd emulation API for Sonarr/Radarr. |
| `GET /StreamHub/Vpn/Status` / `POST /StreamHub/Vpn/Start` | VPN proxy status and on-demand wake. |
| `GET /StreamHub/ui/{asset}` | Modular configuration UI assets (legacy alias: `/AnimeKai/ui/{asset}`). |
| `GET /StreamHub/MovieTv/Stream` | Signed Movie/TV remux stream (legacy alias: `/MovieTv/Stream`). |
| `GET /StreamHub/Migration/Report` | Latest migration dry-run or execution report. |
| `POST /StreamHub/Migration/{DryRun,Execute,ConsumetToDirect,AuditDirectStrms}` | Rclone/Consumet migration and direct `.strm` audit workflows. |

---

## Direct Streaming, Lossless Music, Playlist Import & OpenSubsonic

- **SSRF-Safe HTTP & HLS Relay (`/StreamHub/Internal/Stream/*`):** Loopback-only, HMAC-authenticated playback tickets with DNS/IP validation (`SafeHttp`), HLS playlist rewriting, and image-prefix stripping.
- **Parallel 7-Source Movies & TV Resolution:** Queries enabled film sources concurrently, presents all working sources as selectable versions in Jellyfin, and remembers user preferences.
- **Lossless Music & Synced Lyrics:** Streams CD/24-bit FLAC from Monochrome with Deezer fallback, LRCLIB synced lyrics, ListenBrainz Instant Mix & Radio, "Your Year in Music" stats, and optional FLAC export of starred albums.
- **Playlist Import (`/StreamHub/Import`):** Imports Spotify (links, Ctrl+A+C, JSON export), Apple Music (links, XML export), Deezer, CSV (Exportify/TuneMyMusic/Soundiiz), and plain text song lists matched by ISRC or metadata.
- **OpenSubsonic API (`/StreamHub/rest`):** Compatible with Symfonium, Feishin, Tempo, and play:Sub using per-user app passwords.
- **Catalog Cache & Circuit Breakers:** Stale-while-revalidate caching (`FreshCache`), request coalescing (`InFlight`), automatic health probing (`VideoProbe`, `MonochromeProbe`), and startup/6-hour catalog warming (`CatalogWarmer`).

---

## 6. Whole-History Recommendation Engine & Evening Feed

StreamHub ranks personalized recommendations from each user's full watch history rather than relying on a single recent title:

- **Stratified Diverse Seeding:** Selects up to 24 scope-matched seeds across `top`, `recent`, `genre`, and `already_seen` entries (preventing live-action seeds from bleeding into `anime_*` queries).
- **Multi-Seed Consensus Scoring:** Candidates surfaced by multiple seeds receive escalating bonuses (`1 → 5`, `2 → 10`, `3 → 15`, `4+ → 18` pts), blended with genre/era affinity, Seerr `credits` / favorite-people affinity, movie quality curves (`<7.2` penalty / `>=7.5` bonus), and optional per-user `+10 pt` boost above `PreferredMinEpisodes` (e.g. `>13` ep).
- **Franchise & Diversity Guards:** Enforces strict 1-title-per-franchise deduplication, a soft max-2 cap for single-sole-seed candidates, bare trailing sequel number detection (exempting base franchises), accent-folded `excluded_franchise` rules, `>1` episode started threshold, and automatic Emby/Consumet/Newsletter sync exclusion syncing.
- **Multi-Signal Reasons:** Each result explains *why* it matched (seed consensus count, favorite cast/VA credits, genre/era overlap, episode-length match, or streaming provider badge).

### Recommendations REST API (`/StreamHub/Recommendations/*`)

Legacy alias `/AnimeKai/Recommendations/*` remains registered.

| Method & Path | Description |
|---|---|
| `GET /StreamHub/Recommendations/Users` | Lists Jellyfin users available for recommendation generation. |
| `GET /StreamHub/Recommendations/CacheStatus` | Returns adaptive cache status and freshness telemetry. |
| `GET /StreamHub/Recommendations/EveningFeed` | Curated evening feed sections (alias: `/Evening`). |
| `GET /StreamHub/Recommendations/Sections/{sectionId}` | Fetches a specific recommendation feed section. |
| `GET` / `POST /StreamHub/Recommendations/Generate` | Generates personalized recommendations with optional scope, source, count, and mood prompt. |
| `POST /StreamHub/Recommendations/Request` | Submits a 1-click Seerr and/or internal `.strm` provisioning request. |
| `GET` / `PUT /StreamHub/Recommendations/Preferences` | Reads or updates per-user `PreferLongerSeries`, `PreferredMinEpisodes`, and library scopes. |
| `GET /StreamHub/Recommendations/Dismissals` | Lists a user's `already_seen`, `not_interested`, and `excluded_franchise` entries. |
| `POST` / `DELETE /StreamHub/Recommendations/Dismiss` | Adds or removes a dismissal, external taste seed, or permanent franchise exclusion. |
| `POST /StreamHub/Recommendations/RunAuto` | Admin-only trigger for the scheduled auto-provisioning run. |
