using System.Net.Http;
using System.Text.Json;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Resolves an episode via Consumet proxy when all direct anime sources return 404/unavailable.
/// </summary>
internal static class ConsumetFallbackHelper
{
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(12)
    };
    internal static async Task<string?> ResolveEpisodeIdAsync(
        string consumetBaseUrl,
        string provider,
        Anime anime,
        decimal ep,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(consumetBaseUrl))
        {
            return null;
        }

        var baseUrl = consumetBaseUrl.Trim().TrimEnd('/');
        var prov = string.IsNullOrWhiteSpace(provider) ? "zoro" : provider.Trim();
        var epInt = (int)Math.Truncate(ep);
        if (epInt <= 0)
        {
            return null;
        }

        try
        {
            var http = SharedHttpClient;
            var titles = anime.Aliases.Prepend(anime.Title).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Take(2).ToList();
            foreach (var title in titles)
            {
                var searchUrl = AnimeGapFillService.BuildConsumetSearchUrl(baseUrl, prov, title);
                using var searchResp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                    http, searchUrl, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!searchResp.IsSuccessStatusCode)
                {
                    continue;
                }

                var searchJson = await searchResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(searchJson);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var candidateIds = new List<string>();
                foreach (var item in results.EnumerateArray())
                {
                    var itemTitle = item.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(itemTitle) &&
                        !AnimeGapFillService.IsMatchingSeriesTitle(itemTitle, anime.Title, anime.Aliases.FirstOrDefault()))
                    {
                        continue;
                    }

                    if (item.TryGetProperty("id", out var idEl) && idEl.GetString() is { Length: > 0 } cid)
                    {
                        candidateIds.Add(cid);
                    }
                }

                foreach (var cid in candidateIds.Take(3))
                {
                    var infoUrl = AnimeGapFillService.BuildConsumetInfoUrl(baseUrl, prov, cid);
                    using var infoResp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                        http, infoUrl, cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (!infoResp.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    var infoJson = await infoResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    var info = JsonSerializer.Deserialize<ConsumetAnimeInfo>(infoJson);
                    var match = info?.Episodes?.FirstOrDefault(e => e.Number == epInt);
                    if (match is not null && !string.IsNullOrWhiteSpace(match.Id))
                    {
                        return match.Id;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Consumet fallback resolution failed for {Title} ep {Ep}", anime.Title, ep);
        }

        return null;
    }
}
