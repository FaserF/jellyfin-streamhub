using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Category of a direct StreamHub streaming provider.
/// </summary>
public enum StreamingProviderKind
{
    Film,
    Anime,
    LiveTv
}

/// <summary>
/// Single source-of-truth descriptor for a StreamHub provider across routing, VPN policy,
/// Seerr scanning, health checks, and the configuration UI.
/// </summary>
public sealed record StreamingProviderDescriptor(
    string Id,
    string DisplayName,
    StreamingProviderKind Kind,
    int DefaultOrder,
    bool RequiresVpn,
    string[] KnownHosts,
    string Description,
    bool SupportsSeerrScan,
    Func<StreamingConfiguration, bool>? LegacyEnabledSelector = null);

/// <summary>
/// Centralized immutable catalog of all direct Film, Anime, and Live TV providers.
/// </summary>
public static class StreamingProviderCatalog
{
    public static readonly IReadOnlyList<StreamingProviderDescriptor> All =
    [
        // Movies & TV (TMDB-keyed direct sources)
        new("dexter", "Dexter", StreamingProviderKind.Film, 0, true, ["dexter.pw", "111477.xyz"], "dexter.pw direct 1080p/4K HTTPS index", true, c => c.EnableDexter),
        new("flix", "FlixHQ", StreamingProviderKind.Film, 1, true, ["flixhqz.net", "flixhq.ws"], "FlixHQ direct Movies & TV", true, c => c.EnableFlixHq),
        new("astra", "Astra", StreamingProviderKind.Film, 2, true, ["serverone.insidethisplaceiswarm.cc", "fprime.at"], "fprime.at AES-GCM HLS player (H.264)", true, c => c.EnableAstra),
        new("vidrift", "VidRift", StreamingProviderKind.Film, 3, true, ["embed.vidrift.net", "7movies.ac"], "7Movies / Ghostflix boot API (up to 4K)", true, c => c.EnableVidRift),
        new("vidly", "Vidly", StreamingProviderKind.Film, 4, true, ["vidly.pro"], "TMDB-keyed HLS + English subtitles API", true, c => c.EnableVidly),
        new("vidbolt", "VidBolt", StreamingProviderKind.Film, 5, true, ["vidbolt.xyz"], "TMDB-keyed H.264 HLS resolver", true, c => c.EnableVidBolt),
        new("rive", "Rive", StreamingProviderKind.Film, 6, true, ["www.rivestream.app", "rivestream.app"], "Rivestream / CorsFlix backendfetch API", true, c => c.EnableRive),
        new("punkflix", "Punkflix", StreamingProviderKind.Film, 7, true, ["punkflix.net", "player.cinezo.live"], "Cinezo / ArrowTV JSON HLS endpoint", true, c => c.EnablePunkflix),
        new("vixsrc", "VixSrc", StreamingProviderKind.Film, 8, true, ["vixsrc.to"], "FMHY VixSrc / StreamingUnity HLS player", true),
        new("vidsrc", "VidSrc", StreamingProviderKind.Film, 9, true, ["vidsrc.me", "vidsrc-embed.ru", "cloudnestra.com"], "FMHY VidSrc embed-to-HLS resolver (follows HTTPS redirects)", true),
        new("vidlink", "VidLink", StreamingProviderKind.Film, 10, true, ["vidlink.pro"], "FMHY VidLink Pro TMDB HLS API", true),

        // Anime (direct sources)
        new("zoko", "HiAnime", StreamingProviderKind.Anime, 0, true, ["zokoanime.video", "hianime.fm"], "HiAnime / ZokoAnime direct soft-sub HLS", true, c => c.EnableHiAnime),
        new("animegg", "AnimeGG", StreamingProviderKind.Anime, 1, true, ["www.animegg.org", "animegg.org"], "AnimeGG direct MP4/HLS", true, c => c.EnableAnimeGg),
        new("animeheaven", "AnimeHeaven", StreamingProviderKind.Anime, 2, true, ["animeheaven.me"], "AnimeHeaven direct streams", true, c => c.EnableAnimeHeaven),
        new("anizone", "AniZone", StreamingProviderKind.Anime, 3, true, ["anizone.to"], "FMHY AniZone direct HTML/HLS anime", true),
        new("allanime", "AllAnime", StreamingProviderKind.Anime, 4, true, ["api.allanime.day", "allmanga.to"], "FMHY AllManga GraphQL API (VPN required; Cloudflare-sensitive on some exits)", true),

        // Live TV / IPTV playlists
        new("iptv-org-de", "iptv-org (Germany)", StreamingProviderKind.LiveTv, 0, false, ["iptv-org.github.io"], "Legal community German M3U playlist with EPG", false),
        new("iptv-org-deu", "iptv-org (German Language)", StreamingProviderKind.LiveTv, 1, false, ["iptv-org.github.io"], "Legal DACH / German-language M3U playlist with EPG", false),
        new("free-tv", "Free-TV IPTV", StreamingProviderKind.LiveTv, 2, false, ["raw.githubusercontent.com"], "Legal Free-TV/IPTV curated M3U8 playlist", false),
        new("kodinerds", "Kodinerds IPTV", StreamingProviderKind.LiveTv, 3, false, ["raw.githubusercontent.com"], "Legal DACH Kodinerds M3U playlist", false),
        new("vavoo", "Vavoo / Kool TV", StreamingProviderKind.LiveTv, 4, true, ["www2.vavoo.to", "vavoo.to", "kool.to"], "FMHY Vavoo JSON live TV list (local vavoo-proxy supported)", false)
    ];

    private static readonly Dictionary<string, StreamingProviderDescriptor> ById =
        All.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> UncertainIds =
        All.Where(d => d.RequiresVpn).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, bool> HostVpnPolicy = BuildHostVpnPolicy();

    private static Dictionary<string, bool> BuildHostVpnPolicy()
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in All)
        {
            foreach (var host in descriptor.KnownHosts)
            {
                if (!map.TryGetValue(host, out var existing))
                {
                    map[host] = descriptor.RequiresVpn;
                }
                else
                {
                    map[host] = existing || descriptor.RequiresVpn;
                }
            }
        }

        return map;
    }

    public static IReadOnlySet<string> AllUncertainIds => UncertainIds;

    public static StreamingProviderDescriptor? Get(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ById.TryGetValue(id.Trim(), out var descriptor) ? descriptor : null;

    public static IReadOnlyList<StreamingProviderDescriptor> ByKind(StreamingProviderKind kind) =>
        All.Where(d => d.Kind == kind).OrderBy(d => d.DefaultOrder).ToArray();

    public static string[] OrderFor(StreamingProviderKind kind) =>
        ByKind(kind).Select(d => d.Id).ToArray();

    public static string Label(string id) => Get(id)?.DisplayName ?? id;

    public static bool IsKnownHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim().ToLowerInvariant();
        if (HostVpnPolicy.ContainsKey(normalized))
        {
            return true;
        }

        return HostVpnPolicy.Keys.Any(known => normalized.EndsWith("." + known, StringComparison.OrdinalIgnoreCase));
    }

    public static bool RequiresVpn(string? providerId, string? host = null)
    {
        if (!string.IsNullOrWhiteSpace(providerId) && Get(providerId) is { } descriptor)
        {
            return descriptor.RequiresVpn;
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim().ToLowerInvariant();
        if (HostVpnPolicy.TryGetValue(normalized, out var direct))
        {
            return direct;
        }

        foreach (var kvp in HostVpnPolicy)
        {
            if (normalized.EndsWith("." + kvp.Key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value;
            }
        }

        return false;
    }
}
