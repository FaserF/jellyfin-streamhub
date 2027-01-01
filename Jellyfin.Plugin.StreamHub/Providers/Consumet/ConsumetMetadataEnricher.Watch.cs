using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetMetadataEnricher
{
    private const int MaxWatchCacheEntries = 512;
    private const int MaxWatchNegativeCacheEntries = 512;
    private const int MaxSeriesCacheEntries = 512;

    private static readonly ConcurrentDictionary<string, (DateTime FetchedUtc, ConsumetWatchResponse Watch)> WatchCache = new();
    private static readonly ConcurrentDictionary<string, DateTime> WatchNegativeCache = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<ConsumetWatchResponse?> FetchWatchMetadataAsync(
        HttpClient httpClient,
        string strmUrl,
        string? consumetApiUrl,
        ILogger logger,
        CancellationToken cancellationToken,
        double timeoutSeconds = 12,
        string? preferredAudio = null)
    {
        string baseWatchUrl;
        var m3u8Match = Regex.Match(
            strmUrl,
            @"^(https?://[^/]+)/anime/([^/]+)/stream/([^/]+)/master\.m3u8",
            RegexOptions.IgnoreCase);
        if (m3u8Match.Success)
        {
            baseWatchUrl = $"{m3u8Match.Groups[1].Value}/anime/{m3u8Match.Groups[2].Value}/watch/{Uri.EscapeDataString(m3u8Match.Groups[3].Value)}";
        }
        else
        {
            var mkvMatch = Regex.Match(
                strmUrl,
                @"/AnimeKai/(?:Stream/consumet|ConsumetHls)/([^/]+)/([^/?]+)(?:\.mkv|/master\.m3u8)",
                RegexOptions.IgnoreCase);
            if (!mkvMatch.Success)
            {
                return null;
            }

            var baseUrl = string.IsNullOrWhiteSpace(consumetApiUrl) ? "http://consumet-proxy:3000/" : (consumetApiUrl.EndsWith('/') ? consumetApiUrl : consumetApiUrl + "/");
            baseWatchUrl = $"{baseUrl}anime/{mkvMatch.Groups[1].Value}/watch/{Uri.EscapeDataString(mkvMatch.Groups[2].Value)}";
        }

        var primaryCat = string.Equals(preferredAudio?.Trim(), "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var alternateCat = primaryCat == "dub" ? "sub" : "dub";

        var primary = await FetchSingleWatchCategoryAsync(httpClient, baseWatchUrl, primaryCat, logger, cancellationToken, timeoutSeconds).ConfigureAwait(false);
        var needsFallback = primary == null ||
                            primary.Intro == null ||
                            primary.Outro == null ||
                            primary.DurationSeconds is null or <= 0;
        if (!needsFallback)
        {
            return primary;
        }

        var alternate = await FetchSingleWatchCategoryAsync(httpClient, baseWatchUrl, alternateCat, logger, cancellationToken, timeoutSeconds).ConfigureAwait(false);
        if (primary == null)
        {
            return alternate;
        }

        if (alternate == null)
        {
            return primary;
        }

        return new ConsumetWatchResponse
        {
            Sources = primary.Sources is { Count: > 0 } ? primary.Sources : (alternate.Sources ?? new()),
            DubUrl = !string.IsNullOrWhiteSpace(primary.DubUrl) ? primary.DubUrl : alternate.DubUrl,
            Subtitles = primary.Subtitles is { Count: > 0 } ? primary.Subtitles : (alternate.Subtitles ?? new()),
            DurationSeconds = primary.DurationSeconds is > 0 ? primary.DurationSeconds : alternate.DurationSeconds,
            Intro = primary.Intro ?? alternate.Intro,
            Outro = primary.Outro ?? alternate.Outro
        };
    }

    private static async Task<ConsumetWatchResponse?> FetchSingleWatchCategoryAsync(
        HttpClient httpClient,
        string baseWatchUrl,
        string category,
        ILogger logger,
        CancellationToken cancellationToken,
        double timeoutSeconds)
    {
        var sep = baseWatchUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var watchUrl = $"{baseWatchUrl}{sep}category={Uri.EscapeDataString(category)}";
        var now = DateTime.UtcNow;

        if (WatchCache.TryGetValue(watchUrl, out var cached) && (now - cached.FetchedUtc).TotalMinutes < 30)
        {
            return cached.Watch;
        }

        if (WatchNegativeCache.TryGetValue(watchUrl, out var retryAfter) && now < retryAfter)
        {
            return null;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 30)));
            using var res = await Jellyfin.Plugin.StreamHub.Services.ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                httpClient,
                watchUrl,
                HttpCompletionOption.ResponseContentRead,
                cts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                SetWatchNegativeCache(watchUrl, DateTime.UtcNow.AddSeconds(60));
                return null;
            }

            var json = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var watch = JsonSerializer.Deserialize<ConsumetWatchResponse>(json);
            if (watch != null)
            {
                SetWatchCache(watchUrl, watch);
                WatchNegativeCache.TryRemove(watchUrl, out _);
            }

            return watch;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetWatchNegativeCache(watchUrl, DateTime.UtcNow.AddSeconds(60));
            logger.LogDebug(ex, "Could not fetch Consumet watch metadata from {Url}", watchUrl);
            return null;
        }
    }

    private static void SetWatchCache(string key, ConsumetWatchResponse watch)
    {
        var now = DateTime.UtcNow;
        WatchCache[key] = (now, watch);
        if (WatchCache.Count <= MaxWatchCacheEntries) return;
        var cutoff = now.AddMinutes(-30);
        foreach (var kv in WatchCache)
        {
            if (kv.Value.FetchedUtc < cutoff) WatchCache.TryRemove(kv.Key, out _);
        }

        if (WatchCache.Count > MaxWatchCacheEntries)
        {
            foreach (var kv in WatchCache.OrderBy(x => x.Value.FetchedUtc).Take(WatchCache.Count - MaxWatchCacheEntries))
            {
                WatchCache.TryRemove(kv.Key, out _);
            }
        }
    }

    private static void SetWatchNegativeCache(string key, DateTime retryAfter)
    {
        var now = DateTime.UtcNow;
        WatchNegativeCache[key] = retryAfter;
        if (WatchNegativeCache.Count <= MaxWatchNegativeCacheEntries) return;
        foreach (var kv in WatchNegativeCache)
        {
            if (kv.Value <= now) WatchNegativeCache.TryRemove(kv.Key, out _);
        }

        if (WatchNegativeCache.Count > MaxWatchNegativeCacheEntries)
        {
            foreach (var kv in WatchNegativeCache.OrderBy(x => x.Value).Take(WatchNegativeCache.Count - MaxWatchNegativeCacheEntries))
            {
                WatchNegativeCache.TryRemove(kv.Key, out _);
            }
        }
    }

    private static void SetSeriesCache(string key, EnrichedSeriesMeta meta)
    {
        var now = DateTime.UtcNow;
        SeriesCache[key] = (now, meta);
        if (SeriesCache.Count <= MaxSeriesCacheEntries) return;
        var cutoff = now.AddHours(-12);
        foreach (var kv in SeriesCache)
        {
            if (kv.Value.FetchedUtc < cutoff) SeriesCache.TryRemove(kv.Key, out _);
        }

        if (SeriesCache.Count > MaxSeriesCacheEntries)
        {
            foreach (var kv in SeriesCache.OrderBy(x => x.Value.FetchedUtc).Take(SeriesCache.Count - MaxSeriesCacheEntries))
            {
                SeriesCache.TryRemove(kv.Key, out _);
            }
        }
    }
}
