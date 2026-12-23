using System;
using System.Linq;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Rewrites self-hosted plugin stream URLs to match the incoming client's HTTP origin
/// (via X-Forwarded-Proto/Host or Request.Scheme/Host) so both Tailnet and public/tunnel
/// clients receive a reachable, same-origin playback URL.
/// </summary>
public static class RequestOriginRewriter
{
    private static readonly string[] SelfHostedPrefixes =
    {
        "/AnimeKai/",
        "/StreamHub/",
        "/api/youtubePlugin/",
        "/api/embyPlugin/"
    };

    /// <summary>
    /// Resolves the best origin (scheme + authority) for the current HTTP request, falling back
    /// to <paramref name="configuredPublicUrl"/> when no non-loopback request host is available.
    /// </summary>
    public static string? ResolveClientOrigin(IHttpContextAccessor? httpContextAccessor, string? configuredPublicUrl = null)
    {
        var req = httpContextAccessor?.HttpContext?.Request;
        if (req != null)
        {
            var forwardedHost = FirstHeaderValue(req.Headers["X-Forwarded-Host"]);
            var host = !string.IsNullOrWhiteSpace(forwardedHost)
                ? forwardedHost
                : (req.Host.HasValue ? req.Host.Value : null);

            if (!string.IsNullOrWhiteSpace(host) && !IsLoopbackOrInternalHost(host))
            {
                var forwardedProto = FirstHeaderValue(req.Headers["X-Forwarded-Proto"]);
                var scheme = !string.IsNullOrWhiteSpace(forwardedProto)
                    ? forwardedProto
                    : (string.IsNullOrWhiteSpace(req.Scheme) ? "https" : req.Scheme);
                return $"{scheme}://{host.TrimEnd('/')}";
            }
        }

        if (!string.IsNullOrWhiteSpace(configuredPublicUrl))
        {
            return configuredPublicUrl.Trim().TrimEnd('/');
        }

        return null;
    }

    /// <summary>
    /// Rewrites self-hosted plugin stream URLs to the active client's origin while leaving
    /// external CDN or third-party media URLs untouched.
    /// </summary>
    public static string RewriteSelfHostedUrl(string url, IHttpContextAccessor? httpContextAccessor, string? configuredPublicUrl = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return url;
        }

        if (!IsSelfHostedPath(uri.AbsolutePath))
        {
            return url;
        }

        var origin = ResolveClientOrigin(httpContextAccessor, configuredPublicUrl);
        if (string.IsNullOrWhiteSpace(origin))
        {
            return url;
        }

        return $"{origin}{uri.PathAndQuery}";
    }

    internal static bool IsSelfHostedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return SelfHostedPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FirstHeaderValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var comma = raw.IndexOf(',', StringComparison.Ordinal);
        return (comma >= 0 ? raw[..comma] : raw).Trim();
    }

    private static bool IsLoopbackOrInternalHost(string hostWithOptionalPort)
    {
        var host = hostWithOptionalPort.Trim();
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']', StringComparison.Ordinal);
            if (close > 1)
            {
                host = host[1..close];
            }
        }
        else
        {
            var colon = host.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                host = host[..colon];
            }
        }

        return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "jellyfin", StringComparison.OrdinalIgnoreCase);
    }
}
