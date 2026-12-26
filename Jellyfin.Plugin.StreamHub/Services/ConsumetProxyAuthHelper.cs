using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Applies the configured Consumet proxy API key header (X-Proxy-Api-Key) to outgoing requests.
/// </summary>
internal static class ConsumetProxyAuthHelper
{
    internal const string HeaderName = "X-Proxy-Api-Key";

    internal static string? ResolveApiKey(string? overrideKey = null)
    {
        var key = overrideKey ?? Plugin.Instance?.Configuration?.ConsumetProxyApiKey;
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    internal static void ApplyProxyApiKey(HttpRequestMessage request, string? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resolved = ResolveApiKey(apiKey);
        if (resolved is null)
        {
            return;
        }

        request.Headers.Remove(HeaderName);
        request.Headers.TryAddWithoutValidation(HeaderName, resolved);
    }

    internal static HttpRequestMessage CreateAuthenticatedGet(string url, string? apiKey = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyProxyApiKey(req, apiKey);
        return req;
    }

    internal static Task<HttpResponseMessage> SendAuthenticatedGetAsync(
        HttpClient httpClient,
        string url,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead,
        CancellationToken cancellationToken = default,
        string? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        var req = CreateAuthenticatedGet(url, apiKey);
        return SendAndDisposeRequestAsync(httpClient, req, completionOption, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendAndDisposeRequestAsync(
        HttpClient httpClient,
        HttpRequestMessage req,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        using (req)
        {
            return await httpClient.SendAsync(req, completionOption, cancellationToken).ConfigureAwait(false);
        }
    }
}
