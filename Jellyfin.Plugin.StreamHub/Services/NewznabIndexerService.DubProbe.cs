using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public partial class NewznabIndexerService
{
    private static readonly ConcurrentDictionary<string, (bool HasDub, DateTime ExpiresUtc)> DubProbeCache = new(StringComparer.OrdinalIgnoreCase);

    internal async Task<bool> HasVerifiedDubOrProbeAsync(ConsumetAnimeInfo? info, PluginConfiguration config, CancellationToken cancellationToken)
    {
        if (info is null)
        {
            return false;
        }

        if (HasVerifiedDub(info))
        {
            return true;
        }

        if (info.HasDub.HasValue)
        {
            return false;
        }

        var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant();
        var cacheKey = $"{provider}:{info.Id}";
        if (DubProbeCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return cached.HasDub;
        }

        var ep0Id = info.Episodes is { Count: > 0 } ? info.Episodes[0].Id : null;
        if (string.IsNullOrWhiteSpace(ep0Id) || string.IsNullOrWhiteSpace(config.ConsumetApiUrl))
        {
            return false;
        }

        var hasDub = false;
        var ttl = TimeSpan.FromHours(6);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var url = $"{config.ConsumetApiUrl.TrimEnd('/')}/anime/{provider}/watch/{Uri.EscapeDataString(ep0Id)}?category=dub";
            using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                _httpClient,
                url,
                cancellationToken: cts.Token,
                apiKey: config.ConsumetProxyApiKey).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                hasDub = doc.RootElement.TryGetProperty("sources", out var s)
                    && s.ValueKind == JsonValueKind.Array
                    && s.EnumerateArray().Any(x =>
                        x.TryGetProperty("url", out var u)
                        && u.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(u.GetString()));
            }
            else
            {
                ttl = TimeSpan.FromMinutes(30);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Consumet dub probe skipped for {Key}", cacheKey);
            ttl = TimeSpan.FromMinutes(30);
        }

        DubProbeCache[cacheKey] = (hasDub, DateTime.UtcNow.Add(ttl));
        return hasDub;
    }
}
