using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Misc;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public sealed partial class DirectStreamController
{
    private ObjectResult UpstreamRateLimited(RateLimitedException ex, string label)
    {
        var retrySec = Math.Clamp((int)Math.Ceiling((ex.RetryAfter ?? TimeSpan.FromSeconds(30)).TotalSeconds), 5, 120);
        Response.Headers["Retry-After"] = retrySec.ToString(CultureInfo.InvariantCulture);
        logger.LogWarning("DirectStream rate-limited for {Label}; returning Retry-After={Retry}s", label, retrySec);
        return StatusCode(StatusCodes.Status429TooManyRequests, $"Upstream rate limited; retry after {retrySec}s.");
    }

    private ObjectResult MapUpstreamError(Exception ex, string label)
    {
        if (ex is TimeoutException or OperationCanceledException)
        {
            logger.LogWarning("DirectStream upstream timeout for {Label}: {Msg}", label, ex.Message);
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Upstream streaming source timed out.");
        }

        logger.LogWarning(ex, "DirectStream upstream error for {Label}", label);
        return StatusCode(StatusCodes.Status502BadGateway, "Upstream streaming source returned an error.");
    }

    private async Task<IActionResult?> TryConsumetFallbackAsync(
        Anime anime,
        decimal ep,
        bool preferEng,
        CancellationToken cancellationToken,
        int? expectedDurationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(Config.ConsumetApiUrl))
        {
            return null;
        }

        var provider = string.IsNullOrWhiteSpace(Config.ConsumetProvider) ? "zoro" : Config.ConsumetProvider.Trim();
        var epId = await ConsumetFallbackHelper.ResolveEpisodeIdAsync(
            Config.ConsumetApiUrl, provider, anime, ep, logger, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(epId))
        {
            return null;
        }

        var category = preferEng ? "dub" : "sub";
        var minDurSec = DirectMkvCacheHelper.ResolveMinimumValidDurationSeconds(expectedDurationSeconds);
        logger.LogInformation("DirectStream falling back to Consumet {Provider}/{EpId} ({Category}) for {Title} ep {Ep}", provider, epId, category, anime.Title, ep);
        var cachePath = MkvRemuxHelper.GetConsumetCachePath(provider, epId, category);
        if (System.IO.File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, expectedDurationSeconds, logger, cancellationToken, minDurSec).ConfigureAwait(false))
            {
                MkvDualAudioHelper.Touch(cachePath);
                return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
            }

            try { System.IO.File.Delete(cachePath); } catch (IOException) { /* busy */ }
        }

        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = "video/x-matroska";
            Response.Headers["Accept-Ranges"] = "none";
            return Ok();
        }

        var remuxTask = MkvRemuxHelper.GetInProgressTask(provider, epId, category)
            ?? MkvRemuxHelper.StartOrJoinBackgroundRemux(
                Config.ConsumetApiUrl, provider, epId, category, logger, dynamicResolver: dynamicDirectResolver);
        ProgressiveFileStreamer.TryParseRangeStart(Request.Headers.Range.ToString(), out var startOffset, out var endOffset);
        var streamed = await ProgressiveFileStreamer.StreamGrowingFileAsync(
            $"{cachePath}.part",
            cachePath,
            remuxTask,
            Response,
            startOffset,
            endOffset,
            $"consumet-fallback:{provider}/{epId} ({category})",
            logger,
            cancellationToken).ConfigureAwait(false);
        if (streamed)
        {
            return new EmptyResult();
        }

        if (System.IO.File.Exists(cachePath))
        {
            return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
        }

        var wroteAny = await MkvRemuxHelper.StreamConsumetLiveMkvAsync(
            Config.ConsumetApiUrl,
            provider,
            epId,
            category,
            Response.Body,
            logger,
            cancellationToken,
            onLiveStarted: () =>
            {
                if (!Response.HasStarted)
                {
                    Response.StatusCode = StatusCodes.Status200OK;
                    Response.ContentType = "video/x-matroska";
                    Response.Headers["Accept-Ranges"] = "none";
                    Response.Headers["X-Accel-Buffering"] = "no";
                    Response.Headers["Cache-Control"] = "no-store";
                }
            },
            dynamicResolver: dynamicDirectResolver).ConfigureAwait(false);
        return wroteAny ? new EmptyResult() : StatusCode(StatusCodes.Status502BadGateway);
    }

    internal static string SignPayload(PluginConfiguration config, string provider, string episodeId, string mediaId, long exp)
    {
        var secret = MovieTvController.EnsureSigningSecret(config);
        var payload = $"{provider}:{episodeId}:{mediaId}:{exp}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private async Task<IActionResult?> TryServeCachedOrHeadAsync(string cacheKey, CancellationToken cancellationToken, Func<Task>? onAfterCached = null, int? expectedDurationSeconds = null, bool isMovie = false)
    {
        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var minDurSec = DirectMkvCacheHelper.ResolveMinimumValidDurationSeconds(expectedDurationSeconds, isMovie);
        var cachePath = DirectMkvCacheHelper.GetCachePath(cacheKey);
        if (System.IO.File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, expectedDurationSeconds, logger, cancellationToken, minDurSec).ConfigureAwait(false))
            {
                MkvDualAudioHelper.Touch(cachePath);
                if (onAfterCached is not null)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await onAfterCached().ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Post-cache callback failed for {CacheKey}", cacheKey);
                        }
                    });
                }
                return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
            }

            try { System.IO.File.Delete(cachePath); } catch (IOException) { /* busy */ }
        }

        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = "video/x-matroska";
            Response.Headers["Accept-Ranges"] = "none";
            return Ok();
        }

        var inProgress = DirectMkvCacheHelper.GetInProgressTask(cacheKey);
        if (inProgress is not null)
        {
            var partPath = $"{cachePath}.part";
            ProgressiveFileStreamer.TryParseRangeStart(Request.Headers.Range.ToString(), out var startOffset, out var endOffset);
            var streamed = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                cachePath,
                inProgress,
                Response,
                startOffset,
                endOffset,
                cacheKey,
                logger,
                cancellationToken,
                onStreamStarted: () => TriggerPostCacheCallback(onAfterCached, cacheKey)).ConfigureAwait(false);
            if (streamed)
            {
                return new EmptyResult();
            }

            if (System.IO.File.Exists(cachePath))
            {
                return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
            }

            if (IsNonZeroRangeRequest())
            {
                Response.Headers["Accept-Ranges"] = "none";
                Response.Headers["Retry-After"] = "2";
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        return null;
    }

    private void TriggerPostCacheCallback(Func<Task>? onAfterCached, string cacheKey)
    {
        if (onAfterCached is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await onAfterCached().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Post-cache callback failed for {CacheKey}", cacheKey);
            }
        });
    }

    private bool IsNonZeroRangeRequest()
    {
        if (!Request.Headers.TryGetValue("Range", out var rangeValues))
        {
            return false;
        }

        var rangeStr = rangeValues.ToString();
        return rangeStr.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) &&
               !rangeStr.StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly ConcurrentDictionary<string, DateTimeOffset> DecoyHosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan DecoyHostTtl = TimeSpan.FromMinutes(60);

    internal static void ClearDecoyHosts() => DecoyHosts.Clear();

    internal static void RecordDecoyHost(string siteId, string host)
    {
        if (string.IsNullOrWhiteSpace(siteId) || string.IsNullOrWhiteSpace(host)) return;
        DecoyHosts[$"{siteId}|{host}"] = DateTimeOffset.UtcNow.Add(DecoyHostTtl);
    }

    internal static bool IsKnownDecoyHost(string siteId, string host)
    {
        if (string.IsNullOrWhiteSpace(siteId) || string.IsNullOrWhiteSpace(host)) return false;
        var key = $"{siteId}|{host}";
        if (!DecoyHosts.TryGetValue(key, out var expires)) return false;
        if (expires > DateTimeOffset.UtcNow) return true;
        DecoyHosts.TryRemove(key, out _);
        return false;
    }

    internal static IReadOnlyList<ResolvedVideo> OrderNonDecoyFirst(IReadOnlyList<ResolvedVideo> videos, string siteId)
        => videos.Count <= 1 ? videos : videos.OrderBy(v => IsKnownDecoyHost(siteId, v.Url.Host) ? 1 : 0).ToArray();

    private async Task<(ResolvedVideo Video, double? ProbedDurationSec)?> PickValidDurationVideoAsync(
        IReadOnlyList<ResolvedVideo> videos,
        string siteId,
        Anime anime,
        decimal ep,
        int? expectedDurationSeconds,
        CancellationToken cancellationToken)
    {
        if (videos.Count == 0)
        {
            return null;
        }

        var minDurSec = DirectMkvCacheHelper.ResolveMinimumValidDurationSeconds(expectedDurationSeconds);
        var ordered = OrderNonDecoyFirst(videos, siteId);
        var hasNonDecoy = ordered.Any(v => !IsKnownDecoyHost(siteId, v.Url.Host));
        var probes = 0;
        foreach (var candidate in ordered)
        {
            if (hasNonDecoy && IsKnownDecoyHost(siteId, candidate.Url.Host))
            {
                continue;
            }

            if (probes >= 2)
            {
                return (candidate, null);
            }

            probes++;
            var userAgent = candidate.Headers.TryGetValue("User-Agent", out var ua) ? ua : string.Empty;
            var probed = await DirectMkvCacheHelper.ProbeDurationSecondsAsync(
                candidate.Url.AbsoluteUri, userAgent, logger, cancellationToken, candidate.Headers, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            if (!DirectMkvCacheHelper.IsDurationValidForContent(probed, expectedDurationSeconds))
            {
                RecordDecoyHost(siteId, candidate.Url.Host);
                logger.LogWarning(
                    "Rejecting short/decoy stream ({Dur:F1}s < min {Min:F0}s) from {Site} ({Host}) for {Title} ep {Ep}",
                    probed ?? 0,
                    minDurSec,
                    siteId,
                    candidate.Url.Host,
                    anime.Title,
                    ep);
                continue;
            }

            return (candidate, probed);
        }

        return null;
    }

    private async Task<IActionResult?> ServeCachedOrLiveAsync(
        string cacheKey,
        Playback ticket,
        ResolvedVideo resolved,
        string label,
        CancellationToken cancellationToken,
        Playback? dubTicket = null,
        bool preferEng = false,
        string? audioLang = null,
        Func<Task>? onAfterCached = null,
        bool allowFallbackOnEmptyLive = false,
        int? expectedDurationSeconds = null,
        bool isMovie = false,
        double? knownSubDurationSec = null)
    {
        var cachePath = DirectMkvCacheHelper.GetCachePath(cacheKey);
        var partPath = $"{cachePath}.part";

        DirectMkvCacheHelper.DualAudioSyncDecision syncDecision;
        if (dubTicket is not null)
        {
            syncDecision = await DirectMkvCacheHelper.ResolveDualAudioSyncAsync(
                ticket, dubTicket, preferEng, label, logger, cancellationToken, knownSubDurationSec, expectedDurationSeconds, isMovie).ConfigureAwait(false);
        }
        else
        {
            var probedSub = knownSubDurationSec ?? await DirectMkvCacheHelper.ProbeDurationSecondsAsync(ticket.Url, ticket.Secret, logger, cancellationToken).ConfigureAwait(false);
            syncDecision = new DirectMkvCacheHelper.DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: false, SubDurationSec: probedSub, DubDurationSec: null);
        }

        var activeDurationSec = (dubTicket is not null && syncDecision.UseDubVideo) ? syncDecision.DubDurationSec : syncDecision.SubDurationSec;
        if (!DirectMkvCacheHelper.IsDurationValidForContent(activeDurationSec, expectedDurationSeconds, isMovie))
        {
            var minDurSec = DirectMkvCacheHelper.ResolveMinimumValidDurationSeconds(expectedDurationSeconds, isMovie);
            logger.LogWarning(
                "DirectStream rejected short/decoy stream for {Label}: duration={Dur:F1}s < minimum={Min:F0}s",
                label,
                activeDurationSec ?? 0,
                minDurSec);
            return allowFallbackOnEmptyLive ? null : StatusCode(StatusCodes.Status502BadGateway, "Upstream stream returned a short promo/placeholder clip instead of the full episode.");
        }

        var effectiveDubTicket = (syncDecision.UseDubVideo || syncDecision.IncludeAltAudio) ? dubTicket : null;

        List<string> BuildDiskArgs() =>
            DirectMkvCacheHelper.BuildFfmpegArgs(
                ticket,
                resolved,
                effectiveDubTicket,
                preferEng && effectiveDubTicket is not null,
                audioLang,
                partPath,
                isPipe: false,
                useDubVideo: syncDecision.UseDubVideo,
                includeAltAudio: syncDecision.IncludeAltAudio);

        var remuxTask = DirectMkvCacheHelper.StartOrJoinBackgroundRemux(cacheKey, BuildDiskArgs, logger, expectedDurationSeconds, isMovie);
        ProgressiveFileStreamer.TryParseRangeStart(Request.Headers.Range.ToString(), out var reqStartOffset, out var reqEndOffset);
        var streamedFromCache = await ProgressiveFileStreamer.StreamGrowingFileAsync(
            partPath,
            cachePath,
            remuxTask,
            Response,
            reqStartOffset,
            reqEndOffset,
            label,
            logger,
            cancellationToken,
            onStreamStarted: () => TriggerPostCacheCallback(onAfterCached, cacheKey)).ConfigureAwait(false);
        if (streamedFromCache)
        {
            return new EmptyResult();
        }

        if (System.IO.File.Exists(cachePath))
        {
            TriggerPostCacheCallback(onAfterCached, cacheKey);
            return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
        }

        if (IsNonZeroRangeRequest())
        {
            Response.Headers["Accept-Ranges"] = "none";
            Response.Headers["Retry-After"] = "2";
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var streamed = await DirectMkvCacheHelper.StreamLiveAsync(
            includeDub => DirectMkvCacheHelper.BuildFfmpegArgs(
                ticket,
                resolved,
                includeDub ? effectiveDubTicket : null,
                preferEng && includeDub && effectiveDubTicket is not null,
                audioLang,
                "pipe:1",
                isPipe: true,
                useDubVideo: includeDub && syncDecision.UseDubVideo,
                includeAltAudio: includeDub && syncDecision.IncludeAltAudio),
            effectiveDubTicket is not null,
            Response.Body,
            label,
            logger,
            cancellationToken,
            onLiveStarted: () => TriggerPostCacheCallback(onAfterCached, cacheKey),
            onBeforeWrite: () =>
            {
                Response.StatusCode = StatusCodes.Status200OK;
                Response.ContentType = "video/x-matroska";
                Response.Headers["Accept-Ranges"] = "none";
            }).ConfigureAwait(false);

        if (!streamed && allowFallbackOnEmptyLive && !Response.HasStarted)
        {
            return null;
        }

        return new EmptyResult();
    }

    [HttpGet("misc")]
    [AllowAnonymous]
    public async Task<IActionResult> StreamMiscAsync(
        [FromQuery] string provider = "",
        [FromQuery] string id = "",
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(id) ||
            !MovieTvController.VerifySignature(Config, "misc", provider, id, exp, sig))
        {
            return StatusCode(StatusCodes.Status401Unauthorized, "Unauthorized: invalid or expired stream signature.");
        }

        if (!Config.EnableMiscModule)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Misc module is disabled.");
        }

        var match = miscProviders.FirstOrDefault(p =>
            string.Equals(p.ProviderId, provider.Trim(), StringComparison.OrdinalIgnoreCase) && p.IsEnabled(Config));
        if (match is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Requested Misc provider is disabled.");
        }

        var resolved = await match.ResolveStreamAsync(id.Trim(), Config.MiscAdFreeFiltering, cancellationToken).ConfigureAwait(false);
        if (resolved is null || string.IsNullOrWhiteSpace(resolved.Url))
        {
            return NotFound("No clean playable stream found.");
        }

        var video = new ResolvedVideo(
            Url: new Uri(resolved.Url),
            Quality: "best",
            Headers: resolved.Headers ?? new Dictionary<string, string>(),
            HardcodedEnglishSubtitles: false,
            Hls: resolved.IsHls);

        var playback = relay.Create(
            Guid.Empty,
            video,
            _ => Task.FromResult<IReadOnlyList<ResolvedVideo>>(new[] { video }),
            () => Config.EnableMiscModule && match.IsEnabled(Config));

        return Redirect(playback.Url);
    }
}
