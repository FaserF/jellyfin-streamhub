using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Intro/outro/recap skip segment returned by AniSkip v2 API.
/// </summary>
public sealed record AniSkipSegment(string SkipType, double StartTime, double EndTime);

/// <summary>
/// Client for crowdsourced anime OP/ED/recap timestamps via api.aniskip.com/v2.
/// </summary>
public class AniSkipService
{
    private static readonly ConcurrentDictionary<(int MalId, int Ep, int RoundedLength), (DateTime ExpiresUtc, IReadOnlyList<AniSkipSegment> Segments)> Cache = new();
    private static readonly SemaphoreSlim RateGate = new(1, 1);
    private static DateTime _nextAllowedUtc = DateTime.MinValue;
    private readonly HttpClient _httpClient;
    private readonly ILogger<AniSkipService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AniSkipService"/> class.
    /// </summary>
    public AniSkipService(HttpClient httpClient, ILogger<AniSkipService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Fetches OP/ED/recap skip times for a given MyAnimeList ID and episode number.
    /// When <paramref name="episodeLengthSeconds"/> is &gt; 60, queries that length first and falls back to 0 if not found.
    /// </summary>
    public async Task<IReadOnlyList<AniSkipSegment>> GetSkipTimesAsync(
        int malId,
        int episodeNumber,
        CancellationToken cancellationToken = default,
        double? episodeLengthSeconds = null)
    {
        if (malId <= 0 || episodeNumber <= 0)
        {
            return Array.Empty<AniSkipSegment>();
        }

        var roundedLen = episodeLengthSeconds is > 60 ? (int)Math.Round(episodeLengthSeconds.Value) : 0;
        if (roundedLen > 0)
        {
            var matched = await QueryWithLengthAsync(malId, episodeNumber, roundedLen, cancellationToken).ConfigureAwait(false);
            if (matched.Count > 0)
            {
                return matched;
            }
        }

        return await QueryWithLengthAsync(malId, episodeNumber, 0, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<AniSkipSegment>> QueryWithLengthAsync(
        int malId,
        int episodeNumber,
        int roundedLength,
        CancellationToken cancellationToken)
    {
        var key = (malId, episodeNumber, roundedLength);
        if (Cache.TryGetValue(key, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return cached.Segments;
        }

        try
        {
            var url = $"https://api.aniskip.com/v2/skip-times/{malId}/{episodeNumber}?types=op&types=ed&types=mixed-op&types=mixed-ed&types=recap&episodeLength={roundedLength}";
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await RateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                HttpResponseMessage response;
                try
                {
                    var wait = _nextAllowedUtc - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                    }

                    _nextAllowedUtc = DateTime.UtcNow.AddMilliseconds(200);
                    response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    RateGate.Release();
                }

                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var retryMs = 2500 * (attempt + 1);
                        if (response.Headers.RetryAfter?.Delta is { TotalMilliseconds: > 0 } delta)
                        {
                            retryMs = (int)Math.Clamp(delta.TotalMilliseconds, 1000, 15000);
                        }

                        _nextAllowedUtc = DateTime.UtcNow.AddMilliseconds(retryMs);
                        await Task.Delay(retryMs, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        return Array.Empty<AniSkipSegment>();
                    }

                    var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    var parsed = JsonSerializer.Deserialize<AniSkipResponse>(json);
                    if (parsed == null || !parsed.Found || parsed.Results == null)
                    {
                        IReadOnlyList<AniSkipSegment> empty = Array.Empty<AniSkipSegment>();
                        Cache[key] = (DateTime.UtcNow.AddHours(6), empty);
                        TrimCache();
                        return empty;
                    }

                    var list = new List<AniSkipSegment>(parsed.Results.Count);
                    var seenTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var r in parsed.Results)
                    {
                        if (r.Interval == null)
                        {
                            continue;
                        }

                        var start = Math.Max(0, r.Interval.StartTime);
                        var end = r.Interval.EndTime;
                        if (end <= start || (end - start) < 3.0)
                        {
                            continue;
                        }

                        var skipType = (r.SkipType ?? "op").Trim().ToLowerInvariant();
                        if (seenTypes.Add(skipType))
                        {
                            list.Add(new AniSkipSegment(skipType, start, end));
                        }
                    }

                    Cache[key] = (DateTime.UtcNow.AddHours(12), list);
                    TrimCache();
                    return list;
                }
            }

            return Array.Empty<AniSkipSegment>();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AniSkip lookup failed for MAL {MalId} ep {Episode} (len={Length})", malId, episodeNumber, roundedLength);
            return Array.Empty<AniSkipSegment>();
        }
    }

    private static void TrimCache()
    {
        if (Cache.Count <= 512) return;
        var now = DateTime.UtcNow;
        foreach (var kv in Cache) if (kv.Value.ExpiresUtc <= now) Cache.TryRemove(kv.Key, out _);
        if (Cache.Count > 512) foreach (var kv in Cache.OrderBy(x => x.Value.ExpiresUtc).Take(Cache.Count - 512)) Cache.TryRemove(kv.Key, out _);
    }

    private sealed class AniSkipResponse
    {
        [JsonPropertyName("found")] public bool Found { get; set; }
        [JsonPropertyName("results")] public List<AniSkipResult>? Results { get; set; }
    }

    private sealed class AniSkipResult
    {
        [JsonPropertyName("skipType")] public string? SkipType { get; set; }
        [JsonPropertyName("interval")] public AniSkipInterval? Interval { get; set; }
    }

    private sealed class AniSkipInterval
    {
        [JsonPropertyName("startTime")] public double StartTime { get; set; }
        [JsonPropertyName("endTime")] public double EndTime { get; set; }
    }
}
