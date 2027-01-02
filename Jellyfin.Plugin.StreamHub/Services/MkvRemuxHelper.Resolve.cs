using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class MkvRemuxHelper
{
    private static readonly HttpClient SharedResolveHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };
    private static async Task<(string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, int AltBestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)?> ResolveFfmpegInputsAsync(
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        CancellationToken cancellationToken,
        ConsumetDynamicDirectResolver? dynamicResolver = null,
        ILogger? logger = null)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var cacheKey = $"{provider}_{episodeId}_{cat}";
        if (InputCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return (cached.StreamUrl, cached.AltAudioUrl, cached.DurationSeconds, cached.Subs, cached.BestVideoIdx, cached.AltBestVideoIdx, cached.AudioTracks, cached.EffectiveCat, cached.Headers, cached.ProxyUrl);
        }

        var gate = RemuxLocks.GetOrAdd($"i_{cacheKey}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (InputCache.TryGetValue(cacheKey, out cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                return (cached.StreamUrl, cached.AltAudioUrl, cached.DurationSeconds, cached.Subs, cached.BestVideoIdx, cached.AltBestVideoIdx, cached.AudioTracks, cached.EffectiveCat, cached.Headers, cached.ProxyUrl);
            }

            (string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, int AltBestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)? directFallback = null;
            var preferNativeDirect = Plugin.Instance?.Configuration?.PreferNativeDirectOverConsumet ?? true;
            if (dynamicResolver is not null)
            {
                var direct = await TryResolveDynamicDirectAsync(dynamicResolver, consumetBaseUrl, provider, episodeId, cat, cancellationToken, logger).ConfigureAwait(false);
                if (direct is not null && (preferNativeDirect || direct.Value.AudioTracks.Count > 1 || !string.IsNullOrWhiteSpace(direct.Value.AltAudioUrl)))
                {
                    InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), direct.Value.StreamUrl, direct.Value.AltAudioUrl, direct.Value.DurationSeconds, direct.Value.Subs, direct.Value.BestVideoIdx, direct.Value.AltBestVideoIdx, direct.Value.AudioTracks, direct.Value.EffectiveCat, direct.Value.Headers, direct.Value.ProxyUrl);
                    return direct;
                }

                // Keep single-audio untagged direct stream as fallback when PreferNativeDirectOverConsumet is disabled.
                directFallback = direct;
            }

            var baseUrl = consumetBaseUrl.TrimEnd('/');
            var watchUrl = $"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/watch/{Uri.EscapeDataString(episodeId)}?category={cat}";

            var http = SharedResolveHttpClient;
            string? json = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                        http,
                        watchUrl,
                        HttpCompletionOption.ResponseContentRead,
                        cancellationToken).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    }

                    if ((int)resp.StatusCode != 429 && (int)resp.StatusCode < 500)
                    {
                        break;
                    }
                }
                catch (HttpRequestException) when (attempt == 0)
                {
                    // Retry once after brief backoff
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    logger?.LogDebug(ex, "Consumet watch request failed for {Provider}/{Ep}", provider, episodeId);
                    break;
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                if (directFallback is not null)
                {
                    InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), directFallback.Value.StreamUrl, directFallback.Value.AltAudioUrl, directFallback.Value.DurationSeconds, directFallback.Value.Subs, directFallback.Value.BestVideoIdx, directFallback.Value.AltBestVideoIdx, directFallback.Value.AudioTracks, directFallback.Value.EffectiveCat, directFallback.Value.Headers, directFallback.Value.ProxyUrl);
                    return directFallback;
                }

                return null;
            }

            var watch = JsonSerializer.Deserialize<ConsumetWatchResponse>(json);
            var streamUrl = watch?.Sources?.FirstOrDefault(s => s.IsM3U8)?.Url ?? watch?.Sources?.FirstOrDefault()?.Url;
            if (string.IsNullOrWhiteSpace(streamUrl))
            {
                if (directFallback is not null)
                {
                    InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), directFallback.Value.StreamUrl, directFallback.Value.AltAudioUrl, directFallback.Value.DurationSeconds, directFallback.Value.Subs, directFallback.Value.BestVideoIdx, directFallback.Value.AltBestVideoIdx, directFallback.Value.AudioTracks, directFallback.Value.EffectiveCat, directFallback.Value.Headers, directFallback.Value.ProxyUrl);
                    return directFallback;
                }

                return null;
            }

            var durationSeconds = watch?.DurationSeconds;
            var candidateSubs = (watch?.Subtitles ?? new List<ConsumetSubtitle>())
                .Where(s => !string.IsNullOrWhiteSpace(s.Url))
                .OrderBy(s =>
                {
                    var lang = (s.Lang ?? string.Empty).ToLowerInvariant();
                    if (lang.Contains("german", StringComparison.Ordinal) || lang.Contains("deutsch", StringComparison.Ordinal)) return 0;
                    if (lang.Contains("english", StringComparison.Ordinal)) return 1;
                    if (lang.Contains("japanese", StringComparison.Ordinal)) return 2;
                    return 3;
                })
                .Take(8)
                .ToList();
            var subs = await MkvDualAudioHelper.VerifySubtitlesParallelAsync(http, candidateSubs, cancellationToken).ConfigureAwait(false);
            var effectiveCat = string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(watch?.DubUrl) ? "sub" : cat;
            if (!string.Equals(effectiveCat, cat, StringComparison.OrdinalIgnoreCase))
            {
                logger?.LogInformation(
                    "Consumet {Provider}/{EpisodeId} has no English dub available (dubUrl=null); tagging audio accurately as Japanese (sub fallback).",
                    provider,
                    episodeId);
            }
            var (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, streamUrl, cancellationToken).ConfigureAwait(false);
            string? altAudioUrl = null;
            if (audioTracks.Count <= 1 && (string.Equals(effectiveCat, cat, StringComparison.OrdinalIgnoreCase) || subs.Count == 0))
            {
                var (resolvedAltUrl, extraSubs) = await MkvDualAudioHelper.ResolveAltAudioAsync(http, baseUrl, provider, episodeId, effectiveCat, cancellationToken).ConfigureAwait(false);
                altAudioUrl = string.Equals(effectiveCat, cat, StringComparison.OrdinalIgnoreCase) ? resolvedAltUrl : null;
                if (subs.Count == 0 && extraSubs.Count > 0)
                {
                    var verifiedExtra = await MkvDualAudioHelper.VerifySubtitlesParallelAsync(http, extraSubs.Take(8).ToList(), cancellationToken).ConfigureAwait(false);
                    subs.AddRange(verifiedExtra);
                }
            }

            // Pre-flight check first video + audio HLS segments so a 429/502 CDN does not stall ffmpeg for 100s+
            if (!await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, streamUrl, cancellationToken).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(altAudioUrl) && string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase))
                {
                    var (subUrl, extraSubs) = await MkvDualAudioHelper.ResolveAltAudioAsync(http, baseUrl, provider, episodeId, "dub", cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(subUrl))
                    {
                        altAudioUrl = subUrl;
                        if (subs.Count == 0 && extraSubs.Count > 0)
                        {
                            subs.AddRange(await MkvDualAudioHelper.VerifySubtitlesParallelAsync(http, extraSubs.Take(8).ToList(), cancellationToken).ConfigureAwait(false));
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(altAudioUrl) &&
                    await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, altAudioUrl, cancellationToken).ConfigureAwait(false))
                {
                    streamUrl = altAudioUrl;
                    altAudioUrl = null;
                    effectiveCat = string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase) ? "sub" : effectiveCat;
                    (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, streamUrl, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(altAudioUrl) &&
                     !await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, altAudioUrl, cancellationToken).ConfigureAwait(false))
            {
                altAudioUrl = null;
            }

            // Prevent cross-muxing mismatched video/audio (e.g. Crunchyroll intro bumper present only in dub).
            if (!string.IsNullOrWhiteSpace(altAudioUrl))
            {
                var primaryDurTask = DirectMkvCacheHelper.ProbeDurationSecondsAsync(streamUrl, string.Empty, null, cancellationToken);
                var altDurTask = DirectMkvCacheHelper.ProbeDurationSecondsAsync(altAudioUrl, string.Empty, null, cancellationToken);
                await Task.WhenAll(primaryDurTask, altDurTask).ConfigureAwait(false);
                var sync = DirectMkvCacheHelper.EvaluateDualAudioSync(
                    subDurationSec: string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase) ? altDurTask.Result : primaryDurTask.Result,
                    dubDurationSec: string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase) ? primaryDurTask.Result : altDurTask.Result,
                    preferEng: string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase));

                if (!sync.IncludeAltAudio)
                {
                    if (string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase))
                    {
                        streamUrl = altAudioUrl;
                        altAudioUrl = null;
                        effectiveCat = "dub";
                        subs.Clear();
                        (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, streamUrl, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        altAudioUrl = null;
                    }
                }
            }

            var altBestVideoIdx = 0;
            if (!string.IsNullOrWhiteSpace(altAudioUrl))
            {
                (altBestVideoIdx, _) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, altAudioUrl, cancellationToken).ConfigureAwait(false);
            }

            InputCache[cacheKey] = (DateTime.UtcNow.AddMinutes(5), streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, altBestVideoIdx, audioTracks, effectiveCat, EmptyHeaders, null);
            if (string.Equals(cat, "dub", StringComparison.OrdinalIgnoreCase) && !string.Equals(effectiveCat, "dub", StringComparison.OrdinalIgnoreCase))
            {
                InputCache[$"{provider}_{episodeId}_sub"] = InputCache[cacheKey];
            }

            return (streamUrl, altAudioUrl, durationSeconds, subs, bestVideoIdx, altBestVideoIdx, audioTracks, effectiveCat, EmptyHeaders, null);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<(string StreamUrl, string? AltAudioUrl, int? DurationSeconds, List<ConsumetSubtitle> Subs, int BestVideoIdx, int AltBestVideoIdx, List<(string LangCode, string Title)> AudioTracks, string EffectiveCat, IReadOnlyDictionary<string, string> Headers, string? ProxyUrl)?> TryResolveDynamicDirectAsync(
        ConsumetDynamicDirectResolver dynamicResolver,
        string consumetBaseUrl,
        string provider,
        string episodeId,
        string category,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var direct = await dynamicResolver.TryResolveAsync(provider, episodeId, category, cancellationToken).ConfigureAwait(false);
        if (direct is null)
        {
            return null;
        }

        var primaryUrl = direct.Primary.Url.ToString();
        var primaryHost = direct.Primary.Url.Host;
        var vpnProxyUrl = Plugin.Instance?.Configuration?.VpnProxyUrl;
        string? effectiveProxy = !string.IsNullOrWhiteSpace(vpnProxyUrl) && IsAllowedDirectProxyHost(primaryHost)
            ? vpnProxyUrl.Trim()
            : null;
        if (effectiveProxy is null && IsDirectHostBlocked(primaryHost))
        {
            logger?.LogDebug("Skipping direct source {Source} host {Host} (negative-cached) for {Provider}/{Ep}", LogSanitizer.Sanitize(direct.SourceId), LogSanitizer.Sanitize(primaryHost), LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId));
            return null;
        }

        using var http = CreateHttpClient(direct.Primary.Headers, effectiveProxy);
        if (!await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, primaryUrl, cancellationToken).ConfigureAwait(false))
        {
            // Retry via VpnProxyUrl once if we didn't already use it.
            if (effectiveProxy is null && !string.IsNullOrWhiteSpace(vpnProxyUrl))
            {
                effectiveProxy = vpnProxyUrl.Trim();
                using var proxyHttp = CreateHttpClient(direct.Primary.Headers, effectiveProxy);
                if (await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(proxyHttp, primaryUrl, cancellationToken).ConfigureAwait(false))
                {
                    var (pVideoIdx, pAudio) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(proxyHttp, primaryUrl, cancellationToken).ConfigureAwait(false);
                    var pSubs = (direct.Primary.Subtitles ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Url.ToString())).Take(8)
                        .Select(s => new ConsumetSubtitle { Url = s.Url.ToString(), Lang = string.IsNullOrWhiteSpace(s.Label) ? s.Language : s.Label }).ToList();
                    var pUseLoopback = IsAllowedDirectProxyHost(primaryHost);
                    var pFfmpegPrimary = pUseLoopback ? BuildLoopbackDirectProxyUrl(primaryUrl, direct.Primary.Headers) : primaryUrl;
                    return (pFfmpegPrimary, null, null, pSubs, pVideoIdx, 0, pAudio, category, pUseLoopback ? EmptyHeaders : direct.Primary.Headers, pUseLoopback ? null : effectiveProxy);
                }
            }

            MarkDirectHostBlocked(primaryHost);
            MarkDirectSourceBlocked(direct.SourceId);
            logger?.LogInformation("Direct source {Source} host {Host} failed health probe (proxy={Proxy}) for {Provider}/{Ep}; negative-caching host/source for 15m and falling back to Consumet.", LogSanitizer.Sanitize(direct.SourceId), LogSanitizer.Sanitize(primaryHost), LogSanitizer.Sanitize(effectiveProxy ?? "none"), LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId));
            return null;
        }

        var (bestVideoIdx, audioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, primaryUrl, cancellationToken).ConfigureAwait(false);
        string? altUrl = direct.Alternate?.Url.ToString();
        if (!string.IsNullOrWhiteSpace(altUrl) &&
            !await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(http, altUrl, cancellationToken).ConfigureAwait(false))
        {
            altUrl = null;
        }

        var altBestVideoIdx = 0;
        if (!string.IsNullOrWhiteSpace(altUrl))
        {
            (altBestVideoIdx, _) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(http, altUrl, cancellationToken).ConfigureAwait(false);
        }

        var subs = (direct.Primary.Subtitles ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s.Url.ToString()))
            .Take(8)
            .Select(s => new ConsumetSubtitle { Url = s.Url.ToString(), Lang = string.IsNullOrWhiteSpace(s.Label) ? s.Language : s.Label })
            .ToList();
        // Route ffmpeg through loopback DirectProxy for CDNs that mask MPEG-TS segments as .ts.jpg
        // because ffmpeg 8.1 rejects extension mismatches even with -allowed_segment_extensions ALL.
        var useLoopback = IsAllowedDirectProxyHost(primaryHost);
        var ffmpegPrimary = useLoopback ? BuildLoopbackDirectProxyUrl(primaryUrl, direct.Primary.Headers) : primaryUrl;
        var ffmpegAlt = !string.IsNullOrWhiteSpace(altUrl) && direct.Alternate is not null && IsAllowedDirectProxyHost(direct.Alternate.Url.Host)
            ? BuildLoopbackDirectProxyUrl(altUrl, direct.Alternate.Headers)
            : altUrl;

        // Detect mislabeled dub streams where upstream serves identical Japanese audio on /dub and /sub.
        if (string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase)
            && audioTracks.Count <= 1
            && !string.IsNullOrWhiteSpace(altUrl))
        {
            var dubHashTask = MkvDualAudioHelper.ComputeFirstAudioSegmentHashAsync(http, primaryUrl, cancellationToken);
            var subHashTask = MkvDualAudioHelper.ComputeFirstAudioSegmentHashAsync(http, altUrl, cancellationToken);
            await Task.WhenAll(dubHashTask, subHashTask).ConfigureAwait(false);
            var dubHash = dubHashTask.Result;
            var subHash = subHashTask.Result;
            if (MkvDualAudioHelper.AreAudioTrackHashesIdentical(dubHash, subHash))
            {
                logger?.LogWarning(
                    "Dynamic direct source {Source} returned identical audio for dub and sub on {Provider}/{Ep} (mislabeled dub); probing Consumet proxy for real dub.",
                    LogSanitizer.Sanitize(direct.SourceId),
                    LogSanitizer.Sanitize(provider),
                    LogSanitizer.Sanitize(episodeId));
                var (consumetDubUrl, _) = await MkvDualAudioHelper.ResolveAltAudioAsync(SharedResolveHttpClient, consumetBaseUrl.TrimEnd('/'), provider, episodeId, "sub", cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(consumetDubUrl)
                    && await MkvDualAudioHelper.ProbeHlsSegmentHealthyAsync(SharedResolveHttpClient, consumetDubUrl, cancellationToken).ConfigureAwait(false))
                {
                    var consumetDubHash = await MkvDualAudioHelper.ComputeFirstAudioSegmentHashAsync(SharedResolveHttpClient, consumetDubUrl, cancellationToken).ConfigureAwait(false);
                    if (!MkvDualAudioHelper.AreAudioTrackHashesIdentical(consumetDubHash, subHash))
                    {
                        var (cBestVideoIdx, cAudioTracks) = await MkvDualAudioHelper.ResolveMasterPlaylistInfoAsync(SharedResolveHttpClient, consumetDubUrl, cancellationToken).ConfigureAwait(false);
                        var consumetDurTask = MkvDualAudioHelper.ComputeHlsPlaylistDurationSecondsAsync(SharedResolveHttpClient, consumetDubUrl, cancellationToken);
                        var altDurTask = MkvDualAudioHelper.ComputeHlsPlaylistDurationSecondsAsync(http, altUrl, cancellationToken);
                        await Task.WhenAll(consumetDurTask, altDurTask).ConfigureAwait(false);
                        var altForConsumet = ffmpegAlt;
                        var altIdxForConsumet = altBestVideoIdx;
                        if (!MkvDualAudioHelper.IsAltAudioDurationCompatible(consumetDurTask.Result, altDurTask.Result))
                        {
                            logger?.LogWarning(
                                "Omitting mismatched alt audio for {Provider}/{Ep} (primary={Primary:F1}s vs alt={Alt:F1}s)",
                                LogSanitizer.Sanitize(provider),
                                LogSanitizer.Sanitize(episodeId),
                                consumetDurTask.Result ?? 0,
                                altDurTask.Result ?? 0);
                            altForConsumet = null;
                            altIdxForConsumet = 0;
                        }

                        logger?.LogInformation(
                            "Replaced mislabeled {Source} dub with verified Consumet dub for {Provider}/{Ep} (dual={HasAlt}).",
                            LogSanitizer.Sanitize(direct.SourceId),
                            LogSanitizer.Sanitize(provider),
                            LogSanitizer.Sanitize(episodeId),
                            !string.IsNullOrWhiteSpace(altForConsumet));
                        return (consumetDubUrl, altForConsumet, null, subs, cBestVideoIdx, altIdxForConsumet, cAudioTracks, "dub", EmptyHeaders, null);
                    }
                }

                logger?.LogWarning(
                    "No distinct English dub available for {Provider}/{Ep}; labeling single Japanese audio track as jpn.",
                    LogSanitizer.Sanitize(provider),
                    LogSanitizer.Sanitize(episodeId));
                return (ffmpegPrimary, null, null, subs, bestVideoIdx, 0, audioTracks, "sub", useLoopback ? EmptyHeaders : direct.Primary.Headers, useLoopback ? null : effectiveProxy);
            }
        }

        if (!string.IsNullOrWhiteSpace(ffmpegAlt) && !string.IsNullOrWhiteSpace(altUrl))
        {
            var primaryDurTask = MkvDualAudioHelper.ComputeHlsPlaylistDurationSecondsAsync(http, primaryUrl, cancellationToken);
            var altDurTask = MkvDualAudioHelper.ComputeHlsPlaylistDurationSecondsAsync(http, altUrl, cancellationToken);
            await Task.WhenAll(primaryDurTask, altDurTask).ConfigureAwait(false);
            if (!MkvDualAudioHelper.IsAltAudioDurationCompatible(primaryDurTask.Result, altDurTask.Result))
            {
                logger?.LogWarning(
                    "Omitting mismatched alt audio for {Provider}/{Ep} (primary={Primary:F1}s vs alt={Alt:F1}s)",
                    LogSanitizer.Sanitize(provider),
                    LogSanitizer.Sanitize(episodeId),
                    primaryDurTask.Result ?? 0,
                    altDurTask.Result ?? 0);
                ffmpegAlt = null;
                altBestVideoIdx = 0;
            }
        }

        return (ffmpegPrimary, ffmpegAlt, null, subs, bestVideoIdx, altBestVideoIdx, audioTracks, category, useLoopback ? EmptyHeaders : direct.Primary.Headers, useLoopback ? null : effectiveProxy);
    }

}
