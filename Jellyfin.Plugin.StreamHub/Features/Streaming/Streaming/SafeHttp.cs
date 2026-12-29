using System.Net;
using System.Net.Sockets;
using System.Text;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// SSRF-safe HTTP client that validates DNS resolution, IP addresses, redirects, and response sizes.
/// </summary>
public sealed partial class SafeHttp : IDisposable
{
    public const string UserAgent = "Mozilla/5.0 StreamHub/1.2";
    private readonly HttpClient client;
    private readonly VpnRoutingService? vpnRouting;
    private readonly IServiceScopeFactory? scopeFactory;
    private readonly object proxyLock = new();
    private HttpClient? proxyClient;
    private string? activeProxyUrl;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> DynamicVpnHosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan DynamicVpnTtl = TimeSpan.FromMinutes(60);

    internal static void MarkHostRequiresVpn(string host, TimeSpan? ttl = null)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return;
        }

        DynamicVpnHosts[host.Trim().ToLowerInvariant()] = DateTime.UtcNow.Add(ttl ?? DynamicVpnTtl);
    }

    internal static bool ShouldPreferVpnForHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var key = host.Trim().ToLowerInvariant();
        if (!DynamicVpnHosts.TryGetValue(key, out var expiresUtc))
        {
            return false;
        }

        if (expiresUtc <= DateTime.UtcNow)
        {
            DynamicVpnHosts.TryRemove(key, out _);
            return false;
        }

        return true;
    }

    internal static void ClearDynamicVpnHostsForTest() => DynamicVpnHosts.Clear();

    private sealed record Interfaces(DateTime At, IPAddress[] Addresses);
    private static Interfaces own = new(DateTime.MinValue, []);

    public SafeHttp(IServiceScopeFactory scopeFactory) : this((VpnRoutingService?)null)
    {
        this.scopeFactory = scopeFactory;
    }

    public SafeHttp(VpnRoutingService? vpnRouting = null)
    {
        this.vpnRouting = vpnRouting;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            EnableMultipleHttp2Connections = true,
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
                if (addresses.Length == 0 || addresses.Any(a => !IsPublicAddress(a)))
                {
                    throw new HttpRequestException("Source resolved to a non-public address.");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        var b = address.GetAddressBytes();
        if (b.Length == 16 && b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4..12].All(x => x == 0))
        {
            return IsPublicAddress(new IPAddress(b[12..]));
        }

        if (b.Length == 16 && b[0] == 0x20 && b[1] == 0x02)
        {
            return IsPublicAddress(new IPAddress(b[2..6]));
        }

        if (b.Length == 16 && b[0] == 0x20 && b[1] == 0x01 && ((b[2] == 0 && b[3] == 0) || (b[2] == 0x0d && b[3] == 0xb8)))
        {
            return false;
        }

        if (b.Length == 16)
        {
            return (b[0] & 0xe0) == 0x20 && !OwnNetwork(address);
        }

        return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224
            && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] == 168)
            && !(b[0] == 100 && b[1] is >= 64 and <= 127)
            && !(b[0] == 198 && b[1] is 18 or 19)
            && !(b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
            && !(b[0] == 198 && b[1] == 51 && b[2] == 100)
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113)
            && !(b[0] == 192 && b[1] == 88 && b[2] == 99)
            && !OwnNetwork(address);
    }

    private static bool OwnNetwork(IPAddress address)
    {
        var known = Volatile.Read(ref own);
        if (DateTime.UtcNow - known.At > TimeSpan.FromMinutes(5))
        {
            try
            {
                known = new(DateTime.UtcNow, System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(u => u.Address)
                    .Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)
                    .ToArray());
            }
            catch (System.Net.NetworkInformation.NetworkInformationException)
            {
                known = new(DateTime.UtcNow, []);
            }

            Volatile.Write(ref own, known);
        }

        var bytes = address.GetAddressBytes();
        return known.Addresses.Any(local => local.Equals(address)
            || (bytes.Length == 16
                && local.AddressFamily == AddressFamily.InterNetworkV6
                && local.GetAddressBytes().AsSpan(0, 8).SequenceEqual(bytes.AsSpan(0, 8))));
    }

    public static bool IsKnownSite(string host) =>
        StreamingProviderCatalog.IsKnownHost(host)
        || host is "graphql.anilist.co" or "api.themoviedb.org" or MusicLyrics.Host
            or MusicRadio.MusicBrainzHost or MusicRadio.ListenBrainzHost or MusicRadio.LastFmHost
            or Deezer.Host or Deezer.ImageHost or "iptv-org.github.io" or "raw.githubusercontent.com"
        || host == MusicCatalog.ApiHost;

    private static string Host(Uri uri)
    {
        try
        {
            return uri.IdnHost;
        }
        catch (UriFormatException)
        {
            throw new ProviderException("Source returned an unsupported destination.");
        }
    }

    public static void Validate(Uri uri, bool media)
    {
        var host = Host(uri).ToLowerInvariant();
        var site = IsKnownSite(host);
        var heaven = media && AnimeHeavenSource.IsMediaHost(host);
        var cdn = media && (host == "vidcache.net" || host.EndsWith(".vidcache.net", StringComparison.Ordinal));
        if (uri.Scheme != "https"
            || uri.UserInfo.Length > 0
            || (!site && !cdn && !heaven)
            || (!cdn && uri.Port != 443)
            || (cdn && uri.Port is not (443 or 8161 or 8162 or 8163 or 8164 or 8165 or 8166)))
        {
            throw new ProviderException("Source returned an unsupported destination.");
        }
    }

    public static bool Allowed(Uri uri, bool media)
    {
        try
        {
            Validate(uri, media);
            return true;
        }
        catch (ProviderException)
        {
            return false;
        }
    }

    public static void ValidateOpen(Uri uri)
    {
        if (uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length > 0
            || uri.HostNameType is UriHostNameType.Unknown
            || !(uri.IsDefaultPort || uri.Port >= 1024))
        {
            throw new ProviderException("Source returned an unsupported destination.");
        }

        var host = Host(uri).Trim().TrimEnd('.').Trim('[', ']');
        if (string.IsNullOrWhiteSpace(host)
            || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderException("Source returned an unsupported destination.");
        }

        if (IPAddress.TryParse(host, out var literal))
        {
            if (!IsPublicAddress(literal))
            {
                throw new ProviderException("Source returned an unsupported destination.");
            }
        }
        else if (!host.Contains('.', StringComparison.Ordinal))
        {
            throw new ProviderException("Source returned an unsupported destination.");
        }
    }

    internal static bool HasValidVpnProxy(PluginConfiguration? config) =>
        config is { EnableVpn: true } &&
        !string.Equals(config.VpnMode, "Off", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(config.VpnProxyUrl) &&
        Uri.TryCreate(config.VpnProxyUrl.Trim(), UriKind.Absolute, out _);

    internal static bool ShouldUseVpnProxy(PluginConfiguration? config, Uri uri)
    {
        if (!HasValidVpnProxy(config))
        {
            return false;
        }

        if (string.Equals(config!.VpnRouteScope, "All", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var host = Host(uri);
        return ShouldPreferVpnForHost(host) || StreamingProviderCatalog.RequiresVpn(providerId: null, host: host);
    }

    internal static bool IsVpnRequiredForRequest(PluginConfiguration? config, Uri uri, string? providerId = null)
    {
        var host = Host(uri);
        var requiresVpn = StreamingProviderCatalog.RequiresVpn(providerId, host);
        if (!requiresVpn)
        {
            return false;
        }

        return config?.Streaming.RequireVpnForUncertainProviders != false;
    }

}
