<!-- readme:header-start -->
<!-- ha-marketplace:exclude-start -->
<p align="center">
  <img src="https://opengraph.githubassets.com/1/FaserF/jellyfin-streamhub" alt="jellyfin-streamhub Banner" width="100%">
</p>
<!-- ha-marketplace:exclude-end -->

# jellyfin-streamhub

<!-- ha-marketplace:exclude-start -->
[![CI](https://img.shields.io/github/actions/workflow/status/FaserF/jellyfin-streamhub/ci.yml?label=CI&style=flat-square)](https://github.com/FaserF/jellyfin-streamhub/actions/workflows/ci.yml)
[![GitHub Release](https://img.shields.io/github/v/release/FaserF/jellyfin-streamhub?style=flat-square)](https://github.com/FaserF/jellyfin-streamhub/releases)
[![License](https://img.shields.io/github/license/FaserF/jellyfin-streamhub?style=flat-square)](LICENSE)
[![Documentation](https://img.shields.io/badge/docs-Documentation-blue?style=flat-square)](https://faserf.github.io/jellyfin-streamhub/)
<!-- ha-marketplace:exclude-end -->

Universal multi-platform streaming & download hub for Jellyfin: Anime, Live-Action Movies/TV, CloudStream, and Mediathek (ARD, ZDF, ORF, SRF, KiKA, ARTE, 3sat).

## 🧭 Quick Links

[📖 Docs](https://faserf.github.io/jellyfin-streamhub/) · [📦 Installation](#-installation) · [🐛 Issues](https://github.com/FaserF/jellyfin-streamhub/issues) · [🛡️ Security](SECURITY.md) · [🤝 Contributing](#-contributing) · [❤️ Support](#-support-this-project) · [📄 License](#-license)
<!-- readme:header-end -->

<!-- readme:docs-start -->
## 📖 Website, Live Demo & Documentation

> Explore the documentation at **[https://faserf.github.io/jellyfin-streamhub/](https://faserf.github.io/jellyfin-streamhub/)** — configuration guides, usage examples, and troubleshooting.

[⚙️ Configuration](https://faserf.github.io/jellyfin-streamhub/configuration/) · [✨ Features](https://faserf.github.io/jellyfin-streamhub/features/) · [🛡️ Security](https://faserf.github.io/jellyfin-streamhub/security/) · [📄 Consumet Setup](https://faserf.github.io/jellyfin-streamhub/consumet-setup/) · [📄 Credits And Legal](https://faserf.github.io/jellyfin-streamhub/credits-and-legal/) · [📄 Newsletter](https://faserf.github.io/jellyfin-streamhub/newsletter/) · [📄 Providers](https://faserf.github.io/jellyfin-streamhub/providers/) · [📄 Seerr And Arr](https://faserf.github.io/jellyfin-streamhub/seerr-and-arr/)
<!-- readme:docs-end -->

<!-- readme:auto-start -->

## 🏗️ Overview

Universal multi-platform streaming & download hub for Jellyfin: Anime, Live-Action Movies/TV, CloudStream, and Mediathek (ARD, ZDF, ORF, SRF, KiKA, ARTE, 3sat).

### Personalized Recommendations

- **Whole-history multi-seed engine:** Combines Seerr/TMDb discovery with optional OmniRoute AI, stratified seeds (`top` / `recent` / `genre` / `already_seen`), multi-seed consensus scoring, and Seerr `credits` affinity.
- **Per-user taste tuning:** Automatic proportional `0–100%` anime vs. live-action ratio (`<2%` watched → `0` anime picks), opt-in soft boost for longer series (e.g. `>13` episodes without excluding 12-ep shows), and `>1` episode started threshold.
- **Clean exclusions & control:** External `already_seen` titles act as taste seeds while staying excluded; accent-folded `excluded_franchise` rules block entire franchises; Emby/Consumet/Newsletter sync exclusions are auto-excluded (opt-out).

## 📋 Prerequisites

- Jellyfin Server 10.9+ (or compatible fork)
- .NET 10 SDK (only when building from source)

## 🔌 Integrations & Protocols

| Integration | Protocol | Description |
| :--- | :--- | :--- |
| **Jellyfin Suite** | `auto-discovery` | Media playback, sessions & IssueReporter hooks |

## 🛠️ Troubleshooting

- Check application or Home Assistant logs with debug logging enabled.
- Open an issue at `https://github.com/FaserF/jellyfin-streamhub/issues` with relevant log output.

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
## 🤝 Contributing

Contributions, issues, and feature requests are welcome via the [issues page](https://github.com/FaserF/jellyfin-streamhub/issues).

## 📄 License

Distributed under the [MIT License](LICENSE).
<!-- readme:footer-end -->
