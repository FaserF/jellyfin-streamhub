using System.Net;
using System.Net.Sockets;
using System.Text;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed partial class SafeHttp
{
    internal async Task<HttpClient> SelectClientAsync(Uri uri, string? providerId, CancellationToken ct)
    {
        var config = Plugin.Instance?.Configuration;
        var host = Host(uri);
        var isDexterHost = string.Equals(host, "dexter.pw", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".dexter.pw", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "111477.xyz", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".111477.xyz", StringComparison.OrdinalIgnoreCase);

        if (isDexterHost && uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ProviderException("Dexter sources require HTTPS.");
        }

        var useProxy = ShouldUseVpnProxy(config, uri);
        if (IsVpnRequiredForRequest(config, uri, providerId) && !useProxy)
        {
            throw new ProviderException($"Provider '{providerId ?? host}' requires an active VPN proxy (EnableVpn and VpnProxyUrl).");
        }

        if (!useProxy || config is null)
        {
            return client;
        }

        return await EnsureProxyClientAsync(config, ct).ConfigureAwait(false);
    }

    private async Task<HttpClient> EnsureProxyClientAsync(PluginConfiguration config, CancellationToken ct)
    {
        if (string.Equals(config.VpnMode, "KomodoOnDemand", StringComparison.OrdinalIgnoreCase))
        {
            if (vpnRouting is not null)
            {
                await vpnRouting.EnsureStartedAsync(config, ct).ConfigureAwait(false);
            }
            else if (scopeFactory is not null)
            {
                using var scope = scopeFactory.CreateScope();
                var scopedVpn = scope.ServiceProvider.GetService<VpnRoutingService>();
                if (scopedVpn is not null)
                {
                    await scopedVpn.EnsureStartedAsync(config, ct).ConfigureAwait(false);
                }
            }
        }

        var rawProxy = config.VpnProxyUrl.Trim();
        lock (proxyLock)
        {
            if (proxyClient is not null && string.Equals(activeProxyUrl, rawProxy, StringComparison.Ordinal))
            {
                return proxyClient;
            }

            proxyClient?.Dispose();
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = true,
                Proxy = new WebProxy(new Uri(rawProxy, UriKind.Absolute)),
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                EnableMultipleHttp2Connections = false
            };
            var created = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
                DefaultRequestVersion = HttpVersion.Version11,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
            };
            created.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            proxyClient = created;
            activeProxyUrl = rawProxy;
            return created;
        }
    }

    public async Task<HttpResponseMessage> OpenAsync(
        Uri uri,
        bool media,
        CancellationToken ct,
        string? range = null,
        string? json = null,
        bool head = false,
        IReadOnlyDictionary<string, string>? headers = null,
        bool open = false,
        IReadOnlyDictionary<string, string>? form = null)
    {
        var originalHost = uri.IdnHost;
        var secure = uri.Scheme == Uri.UriSchemeHttps;
        for (var redirect = 0; redirect < 6; redirect++)
        {
            if (open)
            {
                ValidateOpen(uri);
            }
            else
            {
                Validate(uri, media);
            }

            HttpRequestMessage BuildRequest(Uri targetUri)
            {
                var req = new HttpRequestMessage(
                    head ? HttpMethod.Head : json is null && form is null ? HttpMethod.Get : HttpMethod.Post,
                    targetUri);

                if (json is not null)
                {
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    req.Headers.Accept.TryParseAdd("application/json");
                }
                else if (form is not null)
                {
                    req.Content = new FormUrlEncodedContent(form);
                }

                if (headers is not null)
                {
                    foreach (var pair in headers)
                    {
                        if (pair.Key is not ("Referer" or "Origin" or "Cookie" or "Authorization" or "x-embed-parent")
                            || (pair.Key == "Authorization" && originalHost is not ("api.themoviedb.org" or PlaylistImport.SpotifyPlayerApi)))
                        {
                            throw new ProviderException("Unsupported source header.");
                        }

                        if (pair.Key is not ("Cookie" or "Authorization") || (targetUri.IdnHost == originalHost && (!secure || targetUri.Scheme == Uri.UriSchemeHttps)))
                        {
                            req.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                        }
                    }
                }

                if (targetUri.IdnHost is MusicRadio.MusicBrainzHost or MusicRadio.ListenBrainzHost)
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", MusicRadio.ContactAgent);
                }

                if (range is not null)
                {
                    req.Headers.Range = System.Net.Http.Headers.RangeHeaderValue.Parse(range);
                }

                return req;
            }

            var selectedClient = await SelectClientAsync(uri, providerId: null, ct).ConfigureAwait(false);
            if (!ReferenceEquals(selectedClient, client))
            {
                await EnsurePublicHostAsync(uri, ct).ConfigureAwait(false);
            }

            HttpResponseMessage response;
            using (var request = BuildRequest(uri))
            {
                response = await selectedClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }

            // Dynamic 403/429 fallback: retry once through the configured VPN proxy without hardcoding host bypass lists.
            var config = Plugin.Instance?.Configuration;
            if (ReferenceEquals(selectedClient, client)
                && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                && HasValidVpnProxy(config)
                && config is not null)
            {
                MarkHostRequiresVpn(uri.IdnHost);
                response.Dispose();
                var vpnClient = await EnsureProxyClientAsync(config, ct).ConfigureAwait(false);
                await EnsurePublicHostAsync(uri, ct).ConfigureAwait(false);
                using var retryRequest = BuildRequest(uri);
                response = await vpnClient.SendAsync(retryRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                var next = new Uri(uri, location);
                if ((json is not null || form is not null) && ((int)response.StatusCode is not (307 or 308) || next.IdnHost != uri.IdnHost))
                {
                    (json, form) = (null, null);
                }

                uri = next;
                response.Dispose();
                continue;
            }

            return response;
        }

        throw new ProviderException("Too many source redirects.");
    }

    private static async Task EnsurePublicHostAsync(Uri uri, CancellationToken ct)
    {
        var host = Host(uri).Trim().TrimEnd('.').Trim('[', ']');
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            throw new ProviderException("Source host could not be resolved safely.");
        }

        if (addresses.Length == 0 || addresses.Any(a => !IsPublicAddress(a)))
        {
            throw new ProviderException("Source resolved to a non-public address.");
        }
    }

    public async Task<string> TextAsync(
        Uri uri,
        CancellationToken ct,
        string? json = null,
        IReadOnlyDictionary<string, string>? headers = null,
        bool open = false,
        IReadOnlyDictionary<string, string>? form = null,
        TimeSpan? limit = null) =>
        (await PageAsync(uri, ct, json, headers, open, form, limit)).Text;

    public async Task<(Uri Final, string Text)> PageAsync(
        Uri uri,
        CancellationToken ct,
        string? json = null,
        IReadOnlyDictionary<string, string>? headers = null,
        bool open = false,
        IReadOnlyDictionary<string, string>? form = null,
        TimeSpan? limit = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit ?? TimeSpan.FromSeconds(30));
        using var response = await OpenAsync(uri, false, timeout.Token, json: json, headers: headers, open: open, form: form);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new RateLimitedException($"{uri.IdnHost} is rate limiting requests. Please try again in a minute.", RetryAfter(response));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new SourceStatusException((int)response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + count > 4 * 1024 * 1024)
            {
                throw new ProviderException("Source response is too large.");
            }

            output.Write(buffer, 0, count);
        }

        return (response.RequestMessage?.RequestUri ?? uri, Encoding.UTF8.GetString(output.ToArray()));
    }

    public static async Task<HttpResponseMessage> PatientAsync(
        Func<Task<HttpResponseMessage>> open,
        CancellationToken ct,
        int attempts = 3,
        bool outages = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage response;
            try
            {
                response = await open();
            }
            catch (Exception ex) when (outages && attempt < attempts && ex is HttpRequestException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                continue;
            }

            var again = response.StatusCode == HttpStatusCode.TooManyRequests || (outages && (int)response.StatusCode >= 500);
            if (!again || attempt >= attempts)
            {
                return response;
            }

            var wait = RetryAfter(response) is { } after && after > TimeSpan.Zero && after <= TimeSpan.FromSeconds(5)
                ? after
                : TimeSpan.FromSeconds(attempt);
            response.Dispose();
            await Task.Delay(wait, ct);
        }
    }

    public async Task<HttpResponseMessage> MediaAsync(Uri uri, TimeSpan limit, CancellationToken ct, string? range = null, bool head = false)
    {
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headers.CancelAfter(limit);
        return await OpenAsync(uri, true, headers.Token, range, head: head);
    }

    public static TimeSpan? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - DateTimeOffset.UtcNow,
        _ => null
    };

    public void Dispose()
    {
        client.Dispose();
        lock (proxyLock)
        {
            proxyClient?.Dispose();
            proxyClient = null;
        }
    }
}
