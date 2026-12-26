using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public partial class AnimeController
{
    internal const int MaxBufferedAssetBytes = 16 * 1024 * 1024;
    private const int MaxRezeroRemuxLocks = 64;

    private static string SanitizeCacheToken(string raw)
    {
        var chars = raw.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var cleaned = new string(chars).Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "item" : (cleaned.Length > 120 ? cleaned[..120] : cleaned);
    }

    private static void PruneRezeroLocks(string activeKey)
    {
        if (RezeroRemuxLocks.Count <= MaxRezeroRemuxLocks)
        {
            return;
        }

        foreach (var kvp in RezeroRemuxLocks)
        {
            if (RezeroRemuxLocks.Count <= MaxRezeroRemuxLocks / 2)
            {
                break;
            }

            if (!string.Equals(kvp.Key, activeKey, StringComparison.Ordinal) && kvp.Value.CurrentCount == 1)
            {
                RezeroRemuxLocks.TryRemove(kvp.Key, out _);
            }
        }
    }

    internal static bool TryNormalizeRelativeAssetPath(string? rawAsset, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawAsset))
        {
            return false;
        }

        var decoded = rawAsset;
        for (var i = 0; i < 4; i++)
        {
            var next = Uri.UnescapeDataString(decoded);
            if (string.Equals(next, decoded, StringComparison.Ordinal))
            {
                break;
            }

            decoded = next;
        }

        if (decoded.Any(c => char.IsControl(c) || c is '\\' or '?' or '#') || decoded.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        var rawSegments = decoded.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Length == 0 || rawSegments.Any(s => s is "." or ".." || s.Contains(':')))
        {
            return false;
        }

        normalized = string.Join('/', rawSegments.Select(Uri.EscapeDataString));
        return true;
    }

    internal static bool IsSafePathToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var decoded = raw;
        for (var i = 0; i < 4; i++)
        {
            var next = Uri.UnescapeDataString(decoded);
            if (string.Equals(next, decoded, StringComparison.Ordinal))
            {
                break;
            }

            decoded = next;
        }

        return !decoded.Any(c => char.IsControl(c) || c is '/' or '\\' or '?' or '#')
            && !decoded.Contains("..", StringComparison.Ordinal);
    }

    internal static async Task<byte[]?> ReadBytesCappedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength.Value > maxBytes)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    internal static async ValueTask<Stream> SafePublicConnectCallbackAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host.Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var literalIp)
            ? new[] { literalIp }
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

        if (addresses.Length == 0 || addresses.Any(IsBlockedIpAddress))
        {
            throw new HttpRequestException($"Blocked non-public destination host '{host}'.");
        }

        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastError ?? new HttpRequestException($"Could not connect to '{host}'.");
    }

    internal static bool IsBlockedIpAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            var (b0, b1) = (bytes[0], bytes[1]);
            return b0 == 0 || b0 == 10 || (b0 == 100 && b1 is >= 64 and <= 127)
                || b0 == 127 || (b0 == 169 && b1 == 254) || (b0 == 172 && b1 is >= 16 and <= 31)
                || (b0 == 192 && b1 == 0 && bytes[2] == 0) || (b0 == 192 && b1 == 168)
                || (b0 == 198 && (b1 is 18 or 19)) || b0 >= 224;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            return IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any)
                || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                || address.IsIPv6Teredo || (bytes[0] & 0xFE) == 0xFC;
        }

        return true;
    }

    internal static async Task<bool> IsSafePublicHttpsUriAsync(
        Uri? uri,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.Host.Trim().TrimEnd('.').Trim('[', ']');
        if (string.IsNullOrWhiteSpace(host) ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            return !IsBlockedIpAddress(literalIp);
        }

        try
        {
            var resolver = dnsResolver ?? ((h, ct) => Dns.GetHostAddressesAsync(h, ct));
            var addresses = await resolver(host, cancellationToken).ConfigureAwait(false);
            return addresses.Length > 0 && !addresses.Any(IsBlockedIpAddress);
        }
        catch (SocketException)
        {
            return false;
        }
    }

    internal static bool TryResolveRezeroHlsUri(string? path, string? queryString, out Uri? resolvedUri)
    {
        resolvedUri = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var decoded = path;
        for (var i = 0; i < 4; i++)
        {
            var next = Uri.UnescapeDataString(decoded);
            if (string.Equals(next, decoded, StringComparison.Ordinal)) break;
            decoded = next;
        }

        if (decoded.Contains('\0') || decoded.Contains('\\') || decoded.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        var segments = decoded.Split('/');
        if (segments.Any(s => string.Equals(s, "..", StringComparison.Ordinal)) || (segments.Length > 0 && segments[0].Contains(':')))
        {
            return false;
        }

        var baseUri = new Uri("https://media.rezeroperfect.run/", UriKind.Absolute);
        if (!Uri.TryCreate(baseUri, path.TrimStart('/') + (queryString ?? string.Empty), out var candidate)
            || candidate.Scheme != Uri.UriSchemeHttps
            || !string.Equals(candidate.Host, "media.rezeroperfect.run", StringComparison.OrdinalIgnoreCase)
            || !candidate.IsDefaultPort
            || !string.IsNullOrEmpty(candidate.UserInfo))
        {
            return false;
        }

        resolvedUri = candidate;
        return true;
    }
}
