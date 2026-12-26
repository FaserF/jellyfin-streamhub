# VPN & Privacy Best Practices

`Jellyfin.Plugin.StreamHub` supports routing outbound HTTP and HLS stream traffic through an HTTP or SOCKS5 VPN proxy (for example [Gluetun](https://github.com/qdm12/gluetun)) with **on-demand Komodo VPN wake** (`VpnRoutingService`) and zero-downtime transport isolation.

---

## Configuration Reference

| Setting | Default | Purpose |
|---|---|---|
| `EnableVpn` | `false` | Master toggle enabling universal VPN routing for legally uncertain providers. |
| `VpnMode` | `Off` | Proxy mode: `"Off"`, `"HttpProxy"`, `"Socks5Proxy"`, or `"KomodoOnDemand"`. |
| `VpnProxyUrl` | `""` | HTTP/SOCKS5 proxy URL exposed by the VPN container (e.g. `http://vpn-proxy:8888` or `socks5://gluetun:1080`). |
| `VpnRouteScope` | `UncertainOnly` | Routing scope: `"UncertainOnly"` (routes scraper & stream traffic via VPN while keeping metadata APIs direct) or `"All"`. |
| `VpnPreferredCountry` | `CH` | Preferred VPN exit country code (`CH`, `NL`, `AL`, `DE`, `US`, `GB`). |
| `VpnKomodoUrl` | `""` | Komodo Core API URL for on-demand VPN stack startup (e.g. `http://127.0.0.1:9120`). |
| `VpnKomodoApiKey` | `""` | Komodo API Key (`X-Api-Key`) for on-demand VPN stack startup. |
| `VpnKomodoApiSecret` | `""` | Komodo API Secret (`X-Api-Secret`) for on-demand VPN stack startup. |
| `VpnKomodoStackId` | `""` | Komodo Stack ID for the VPN container (e.g. `privado-exit-node`). |

---

## `consumet-proxy` Privacy Hardening

For maximum DNS/TLS privacy on the bundled `consumet-proxy` container:

1. **Attach to Gluetun (`network_mode: service:gluetun`):** Guarantees all scraper requests exit through the VPN tunnel with a firewall kill-switch.
2. **DNS-over-HTTPS (`DOH_ENABLED=true`):** Forces Node.js DNS lookups over DoH (`1.1.1.1` / `9.9.9.9`) so plaintext UDP port-53 DNS leaks cannot occur inside the container.

---

## Security & Privacy Risks

1. **Upstream IP Visibility:** Without a VPN proxy (`VpnMode = Off`), third-party streaming CDNs and scraper targets see your server's public IP address.
2. **ISP / DNS Metadata:** Even with HTTPS, unencrypted DNS queries and TLS SNI headers reveal the domains contacted to your ISP or local network operator. Enable `DOH_ENABLED=true` in `consumet-proxy` and route through a trusted VPN proxy (e.g., Gluetun with built-in kill-switch) if you require transport-level privacy.
3. **VPN Kill-Switch & Fail-Open Risk:** If your VPN container crashes or restarts while `VpnMode = Off` or misconfigured, traffic may fail or fall back depending on container networking. For strict isolation, attach `consumet-proxy` to a Gluetun container network (`network_mode: service:gluetun`) with firewall kill-switch enabled.
4. **On-Demand Wake Latency:** `KomodoOnDemand` adds a one-time cold-start delay (typically 5–15 seconds) on the first stream request while the VPN stack boots.
5. **Upstream Rate Limits & Blocks:** Shared VPN exit IPs are more frequently rate-limited (`HTTP 429`) or challenged by Cloudflare/upstream CDNs. Keep `VpnRouteScope = UncertainOnly` so AniList/AniSkip/Jikan are not affected by shared VPN IP blocks.
6. **Legal & Compliance Responsibility:** Streaming copyrighted material from unauthorized third-party sources may violate local laws or terms of service in your jurisdiction. You are solely responsible for ensuring your use of this plugin, any configured third-party providers, and any VPN services complies with applicable laws.

## Provider traffic policy

- External provider media and site requests made through `SafeHttp` are HTTPS-only (port 443) and restricted to hosts registered in `StreamingProviderCatalog` (plus metadata/music hosts).
- **Unified Fail-Closed Enforcement (`RequireVpnForUncertainProviders`, default `true`):** Every provider marked `RequiresVpn = true` in `StreamingProviderCatalog` (all direct Film, Anime, and direct Vavoo sources) refuses direct unproxied requests unless `EnableVpn = true` and `VpnProxyUrl` is configured.
- **`KomodoOnDemand` Auto-Wake:** When `VpnMode = KomodoOnDemand`, `SafeHttp` automatically invokes `VpnRoutingService.EnsureStartedAsync` before forwarding traffic through the VPN proxy.
- **Direct Bypass:** Metadata APIs (AniList, TMDB, Jikan, AniSkip, MusicBrainz, etc.) and legal community IPTV playlists (`iptv-org`, `free-tv`, `kodinerds`) stay direct so shared VPN exit limits do not affect discovery or EPG/M3U refreshes.
