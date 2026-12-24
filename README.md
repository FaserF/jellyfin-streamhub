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
## 📖 Website, Live Demo & Documentation

> Explore the website & interactive documentation at **[https://faserf.github.io/jellyfin-streamhub/](https://faserf.github.io/jellyfin-streamhub/)** — featuring full-text search, dark/light mode, configuration guides, and FAQ.

[⚙️ Configuration](https://faserf.github.io/jellyfin-streamhub/configuration/) · [✨ Features](https://faserf.github.io/jellyfin-streamhub/features/) · [🛡️ Security](https://faserf.github.io/jellyfin-streamhub/security/) · [📄 Consumet Setup](https://faserf.github.io/jellyfin-streamhub/consumet-setup/) · [📄 Credits And Legal](https://faserf.github.io/jellyfin-streamhub/credits-and-legal/) · [📄 Newsletter](https://faserf.github.io/jellyfin-streamhub/newsletter/) · [📄 Providers](https://faserf.github.io/jellyfin-streamhub/providers/) · [📄 Seerr And Arr](https://faserf.github.io/jellyfin-streamhub/seerr-and-arr/)
<!-- readme:docs-end -->

<!-- readme:auto-start -->

## 🏗️ Architecture Overview

Universal multi-platform streaming & download hub for Jellyfin: AnimeKai, Live-Action Movies/TV, CloudStream, and Mediathek (ARD, ZDF, ORF, SRF, KiKA, ARTE, 3sat). (`v1.0.1-dev0`)

- **Type:** `jellyfin-plugin`
- **Repository:** `https://github.com/FaserF/jellyfin-streamhub`
- **Detected CLI Flags:** 17 option(s)

## 📋 Prerequisites

- Jellyfin Server 10.9+ (or compatible fork)
- .NET 8 SDK (only when building from source)

## 🚀 Quickstart

```bash
git clone https://github.com/FaserF/jellyfin-streamhub.git
cd jellyfin-streamhub
```

## ⚙️ Configuration

| Flag | Scope | Type | Description |
| :--- | :--- | :--- | :--- |
| `--captions` | `cli` | `option` | Detected CLI option |
| `--changelog-file` | `cli` | `option` | Detected CLI option |
| `--channel` | `cli` | `option` | Detected CLI option |
| `--format` | `cli` | `option` | Detected CLI option |
| `--language` | `cli` | `option` | Detected CLI option |
| `--manifest-path` | `cli` | `option` | Detected CLI option |
| `--out-dir` | `cli` | `option` | Detected CLI option |
| `--quality` | `cli` | `option` | Detected CLI option |
| `--rclone-target` | `cli` | `option` | Detected CLI option |
| `--remove` | `cli` | `option` | Detected CLI option |
| `--repo` | `cli` | `option` | Detected CLI option |
| `--season` | `cli` | `option` | Detected CLI option |
| `--tag` | `cli` | `option` | Detected CLI option |
| `--update-meta` | `cli` | `option` | Detected CLI option |
| `--url` | `cli` | `option` | Detected CLI option |
| `--version` | `cli` | `option` | Detected CLI option |
| `--zip-path` | `cli` | `option` | Detected CLI option |

## 🔗 Automatic FaserF Ecosystem Connectors

| Connector | Protocol | Integration |
| :--- | :--- | :--- |
| **Jellyfin Suite** | `auto-discovery` | Media playback, sessions & IssueReporter hooks |

## 🛠️ Troubleshooting

- Check application / Home Assistant logs with `debug` logging enabled.
- Verify `/api/health` returns `200 OK` (for services/add-ons with a web backend).
- Open an issue at `https://github.com/FaserF/jellyfin-streamhub/issues` with redacted diagnostics.

<!-- readme:auto-end -->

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
