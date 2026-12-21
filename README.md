<!-- readme:header-start -->
<!-- ha-marketplace:exclude-start -->
<p align="center">
  <img src="https://capsule-render.vercel.app/api?type=waving&color=aa5cc3&height=200&section=header&text=jellyfin-streamhub&fontSize=44&fontColor=ffffff&fontAlignY=40&desc=Universal%20multi-platform%20streaming%20%26%20download%20hub%20for%20Jellyfin%3A%20AnimeKai%2C%20Live-Action%20M...&descAlignY=68&descSize=18" alt="jellyfin-streamhub Banner" width="100%">
</p>
<!-- ha-marketplace:exclude-end -->

# jellyfin-streamhub

<!-- ha-marketplace:exclude-start -->
[![CI](https://github.com/FaserF/jellyfin-streamhub/actions/workflows/ci.yml/badge.svg)](https://github.com/FaserF/jellyfin-streamhub/actions/workflows/ci.yml)
[![GitHub Release](https://img.shields.io/github/v/release/FaserF/jellyfin-streamhub?style=flat-square)](https://github.com/FaserF/jellyfin-streamhub/releases)
[![License](https://img.shields.io/github/license/FaserF/jellyfin-streamhub.svg?style=flat-square)](LICENSE)
[![Hermes Agent](https://img.shields.io/badge/managed_by-Hermes_Fleet_AI-blue.svg)](https://github.com/apps/faserf-hermes-agent)
[![Documentation](https://img.shields.io/badge/docs-Astro_Starlight-blue.svg?style=flat-square)](https://faserf.github.io/jellyfin-streamhub/)
<!-- ha-marketplace:exclude-end -->

Universal multi-platform streaming & download hub for Jellyfin: AnimeKai, Live-Action Movies/TV, CloudStream, and Mediathek (ARD, ZDF, ORF, SRF, KiKA, ARTE, 3sat).

## 🧭 Quick Links

| | | | |
| :--- | :--- | :--- | :--- |
| [📖 Docs](https://faserf.github.io/jellyfin-streamhub/) | [✨ Features](#-features) | [📦 Installation](#-installation) | [🐛 Issues](https://github.com/FaserF/jellyfin-streamhub/issues) |
| [🛡️ Security](SECURITY.md) | [🤝 Contributing](#-contributing) | [❤️ Support](#-support-this-project) | [📄 License](#-license) |
<!-- readme:header-end -->

<!-- readme:docs-start -->
## 📖 Documentation & Guides

> Browse the interactive documentation UI at **[https://faserf.github.io/jellyfin-streamhub/](https://faserf.github.io/jellyfin-streamhub/)** — featuring full-text search, dark/light mode, configuration guides, and FAQ.

[⚙️ Configuration](https://faserf.github.io/jellyfin-streamhub/configuration/) · [✨ Features](https://faserf.github.io/jellyfin-streamhub/features/) · [🛡️ Security](https://faserf.github.io/jellyfin-streamhub/security/) · [📄 Consumet Setup](https://faserf.github.io/jellyfin-streamhub/consumet-setup/) · [📄 Credits And Legal](https://faserf.github.io/jellyfin-streamhub/credits-and-legal/) · [📄 Newsletter](https://faserf.github.io/jellyfin-streamhub/newsletter/) · [📄 Providers](https://faserf.github.io/jellyfin-streamhub/providers/) · [📄 Seerr And Arr](https://faserf.github.io/jellyfin-streamhub/seerr-and-arr/)
<!-- readme:docs-end -->

<!-- readme:custom-start -->
---

## 📚 Documentation

| Guide | What's Inside |
|---|---|
| **[Supported Providers](docs/providers.md)** | Re:Zero Perfect Run, One Pace, Naruto Kai, Bleach Kai, Consumet HLS, Direct Anime (HiAnime/AnimeGG/AnimeHeaven), Direct Movies/TV (Dexter/FlixHQ/Astra/VidRift/Vidly/VidBolt/Rive/Punkflix), Lossless Music (Monochrome FLAC/Deezer), CloudStream Channel, YouTube Fan-Dubs |
| **[Configuration Reference](docs/configuration.md)** | Complete reference of all ~100 plugin settings, types, and defaults |
| **[Consumet Proxy Setup](docs/consumet-setup.md)** | Docker Compose deployment, environment variables, DoH/HMAC security, and troubleshooting |
| **[Seerr & `*Arr` Integration](docs/seerr-and-arr.md)** | Jellyseerr/Overseerr discovery & async requests + Prowlarr/Sonarr/Radarr Newznab & SABnzbd setup |
| **[Advanced Features & API](docs/features.md)** | Inline `Season 00` specials & movies, AniSkip v2 segments/chapters, metadata anti-poisoning, Rclone migration, REST API |
| **[Built-in Newsletter](docs/newsletter.md)** | Native weekly highlights email (Jellyfin vs. Emby breakdown, YouTube/Anime exclusions, franchise grouping, SMTP + Microsoft Graph) |
| **[VPN & Privacy Routing](docs/vpn-and-privacy.md)** | Gluetun/SOCKS5/HTTP & Komodo on-demand VPN routing, privacy threat model, risks, and legal disclaimer |
| **[Credits & Legal Notice](docs/credits-and-legal.md)** | Upstream project attributions, MIT license, and no-hosted-content disclaimer |

---

## 🌟 Highlights

- **100% Direct HTTPS / Zero-Torrent:** Streams via direct TLS/HTTPS `.strm` pointers—zero BitTorrent swarms, zero DHT, zero seeding.
- **Three Clean Content Categories + Direct Streaming Channels:**
  - **AnimeKai (`/data/animekai`) & Direct Anime Channel:** *Re:Zero - The Perfect Run*, *One Pace*, *Naruto Kai*, *Bleach Kai*, *Consumet* (HiAnime/Zoro/AnimePahe), *Direct Anime* (HiAnime, AnimeGG, AnimeHeaven, AniZone, AllAnime via AniList), and *YouTube Fan-Dub* fallbacks.
  - **Live-Action Movies & TV (`/data/streams/{movies,tv}`) & Direct Film Channel:** *MovieTv* (Consumet/FMHY), *CloudStream* channel parity, and 11-source parallel TMDB direct streaming (*Dexter*, *FlixHQ*, *Astra*, *VidRift*, *Vidly*, *VidBolt*, *Rive*, *Punkflix*, *VixSrc*, *VidSrc*, *VidLink*) via centralized `StreamingProviderCatalog` with unified deduplication, quality ranking, independent `SeerrEnabledProviders[]` scan toggles, and fail-closed VPN enforcement.
  - **Live TV / IPTV (`/StreamHub/LiveTv/playlist.m3u`):** Merged, deduplicated `#EXTM3U` playlist with EPG headers from `iptv-org` (DE/DEU), `Free-TV`, `Kodinerds`, and `Vavoo` (optional `vavoo-proxy` rewrite and atomic export).
  - **Lossless Music Channel & OpenSubsonic (`/StreamHub/rest`):** *Monochrome* (CD & 24-bit FLAC), *Deezer* fallback, *LRCLIB* synced lyrics, *ListenBrainz* Instant Mix/Radio, on-disk song cache, starred album FLAC export, and *Playlist Import* (`/StreamHub/Import` for Spotify, Apple Music, Deezer, CSV, JSON, XML).
  - **Mediathek (`/data/mediathek/{tv,movies}`):** ARD, ZDF, ORF, SRF, KiKA, ARTE, and 3sat via MediathekViewWeb (`.strm` or local downloads, smart subscriptions, missing-episode sync, instance merging, Top Streams, and Recommendations).
  - **Optional Isolated Misc Module (`Z-Misc`, off by default):** Direct JSON API integration for Eporner, RedTube, and optional Hentai with ad-free stream filtering, manual subscriptions, mandatory isolated library, automatic `hidden-user` tagging, and strict per-user visibility enforcement.
- **AI Semantic Search & Discovery:** Built-in vector embedding index, natural-language search popup, and native Jellyfin search fallback (ported from `jellyfin-plugin-ai-search`).
- **Inline Specials & Companion Movies:** Automatically places `Season 00` specials and companion anime movies chronologically inside their parent seasons.
- **Universal Intro/Outro & Chapters:** Native Jellyfin `IMediaSegmentProvider` powered by local NFO markers, AniSkip v2 (`op`/`ed`/`mixed-op`/`mixed-ed`/`recap`), and Consumet fallback across both `.strm` and `.mkv`/`.mp4` episodes.
- **Seerr & `*Arr` Ready:** Non-blocking `/StreamHub/Request` portal with Seerr discovery/notifications plus Newznab (`/StreamHub/Newznab`) and SABnzbd (`/StreamHub/Sabnzbd`) emulation.
- **Selective VPN Routing:** Optional Gluetun/HTTP/SOCKS5/Komodo on-demand VPN tunneling for third-party scrapers while keeping metadata APIs direct.

---

## 🏗️ Architecture

```mermaid
flowchart LR
    Providers["Upstream Providers<br>(Re:Zero, One Pace, Naruto/Bleach Kai,<br>consumet-proxy, CloudStream, YouTube)"] --> Engine["AnimeSyncService &<br>AnimeInlineSpecialsLinker"]
    Seerr["Seerr / *Arr<br>(Jellyseerr, Prowlarr, Sonarr, Radarr)"] --> API["AnimeController<br>(/StreamHub/*)"]
    API --> Engine
    Engine --> Storage["Local NVMe / Library<br>(.strm & .nfo)"]
    Storage --> Jellyfin["Jellyfin Server &<br>AnimeMediaSegmentProvider (AniSkip)"]
```

---

## 🚀 Quick Start

1. **Install Plugin:** Add the plugin repository or copy `Jellyfin.Plugin.StreamHub.dll` into Jellyfin's `plugins/StreamHub/` directory and restart Jellyfin.
2. **Deploy `consumet-proxy` *(optional fallback)*:** Direct Anime (HiAnime, AnimeGG, AnimeHeaven), Direct Movies/TV (8 native sources), Lossless Music (Monochrome/Deezer), and Mediathek all work **100% natively without external proxies**. For optional Consumet fallback (`animepahe`, `gogoanime`, `sflix`, etc.), follow the [Consumet Proxy Setup Guide](docs/consumet-setup.md).
3. **Configure Providers:** Open **Jellyfin Dashboard → Plugins → StreamHub** (all external providers default to `false` until enabled). See [Configuration Reference](docs/configuration.md).
4. **Connect Seerr / `*Arr` *(optional)*:** Follow [Seerr & `*Arr` Integration](docs/seerr-and-arr.md).

---

## 🛠️ Local Build & Tests

```bash
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

---

## 🙏 Credits & Legal

Built with ❤️ on [Jellyfin](https://jellyfin.org/), Consumet (`@consumet/extensions`), [One Pace](https://onepace.net/), [Re:Zero - The Perfect Run](https://rezeroperfect.run/), [AniList](https://anilist.co/), [TMDB](https://www.themoviedb.org/), AniSkip (`api.aniskip.com/v2`), [Monochrome](https://monochrome.tf/), [LRCLIB](https://lrclib.net/), [ListenBrainz](https://listenbrainz.org/), and [Jellyseerr](https://github.com/seerr-team/seerr). See [Credits & Legal Notice](docs/credits-and-legal.md) for full attribution and disclaimers.
<!-- readme:custom-end -->

<!-- readme:install-start -->
## 📦 Installation

1. Open your **Jellyfin Dashboard → Plugins → Repositories**.
2. Add the plugin repository or download the latest release from [GitHub Releases](https://github.com/FaserF/jellyfin-streamhub/releases).
3. Install the plugin from the catalog and restart Jellyfin.
<!-- readme:install-end -->

<!-- readme:support-start -->
## ❤️ Support This Project

> I maintain this project in my **free time** — bug hunting, new features, and testing on real hardware. Every donation helps keep open-source projects independent and 100% free.

<div align="center">

[![GitHub Sponsors](https://img.shields.io/badge/Sponsor%20on-GitHub-%23EA4AAA?style=for-the-badge&logo=github-sponsors&logoColor=white)](https://github.com/sponsors/FaserF)&nbsp;&nbsp;
[![PayPal](https://img.shields.io/badge/Donate%20via-PayPal-%2300457C?style=for-the-badge&logo=paypal&logoColor=white)](https://paypal.me/FaserF)

</div>

More sponsorship options: [https://github.com/sponsors/FaserF](https://github.com/sponsors/FaserF)
<!-- readme:support-end -->

<!-- readme:footer-start -->
## 🤖 Autonomous Agent Commands

Interact with `faserf-hermes-agent[bot]` in issues and pull requests:

- `@faserf-hermes-agent review` — Request an on-demand automated code review.
- `@faserf-hermes-agent resolve` — Request autonomous investigation and bugfix PR generation.
- `@faserf-hermes-agent help` — Display supported commands and capabilities.

## 🤝 Contributing

Contributions, issues, and feature requests are welcome via the [issues page](https://github.com/FaserF/jellyfin-streamhub/issues).

## 📄 License

Distributed under the [MIT License](LICENSE).
<!-- readme:footer-end -->
