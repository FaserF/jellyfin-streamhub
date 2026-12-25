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
        CancellationToken cancellationToken)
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
        logger.LogInformation("DirectStream falling back to Consumet {Provider}/{EpId} ({Category}) for {Title} ep {Ep}", provider, epId, category, anime.Title, ep);
        var cachedPath = await MkvRemuxHelper.EnsureConsumetMkvAsync(
            Config.ConsumetApiUrl, provider, epId, category, logger, cancellationToken, dynamicResolver: dynamicDirectResolver).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(cachedPath) && System.IO.File.Exists(cachedPath))
        {
            return PhysicalFile(cachedPath, "video/x-matroska", enableRangeProcessing: true);
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "video/x-matroska";
        Response.Headers["Accept-Ranges"] = "none";
        await MkvRemuxHelper.StreamConsumetLiveMkvAsync(
            Config.ConsumetApiUrl, provider, epId, category, Response.Body, logger, cancellationToken, dynamicResolver: dynamicDirectResolver).ConfigureAwait(false);
        return new EmptyResult();
    }

    internal static string SignPayload(PluginConfiguration config, string provider, string episodeId, string mediaId, long exp)
    {
        var payload = $"{provider}:{episodeId}:{mediaId}:{exp}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(config.StreamSigningSecret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private async Task<IActionResult?> TryServeCachedOrHeadAsync(string cacheKey, CancellationToken cancellationToken, Func<Task>? onAfterCached = null)
    {
        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var cachePath = DirectMkvCacheHelper.GetCachePath(cacheKey);
        if (System.IO.File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, null, logger, cancellationToken).ConfigureAwait(false))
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
        var isNonZeroRange = IsNonZeroRangeRequest();
        if (inProgress is not null)
        {
            var waitSeconds = isNonZeroRange ? 45 : 8;
            try
            {
                var done = await Task.WhenAny(inProgress, Task.Delay(TimeSpan.FromSeconds(waitSeconds), cancellationToken)).ConfigureAwait(false);
                if (done == inProgress)
                {
                    var readyPath = await inProgress.ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(readyPath) && System.IO.File.Exists(readyPath))
                    {
                        return PhysicalFile(readyPath, "video/x-matroska", enableRangeProcessing: true);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            if (isNonZeroRange)
            {
                Response.Headers["Accept-Ranges"] = "none";
                return StatusCode(StatusCodes.Status416RangeNotSatisfiable);
            }
        }

        return null;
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

    private async Task<IActionResult> ServeCachedOrLiveAsync(
        string cacheKey,
        Playback ticket,
        ResolvedVideo resolved,
        string label,
        CancellationToken cancellationToken,
        Playback? dubTicket = null,
        bool preferEng = false,
        string? audioLang = null,
        Func<Task>? onAfterCached = null)
    {
        var cachePath = DirectMkvCacheHelper.GetCachePath(cacheKey);
        var partPath = $"{cachePath}.part";

        var syncDecision = dubTicket is not null
            ? await DirectMkvCacheHelper.ResolveDualAudioSyncAsync(ticket, dubTicket, preferEng, label, logger, cancellationToken).ConfigureAwait(false)
            : new DirectMkvCacheHelper.DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: false, SubDurationSec: null, DubDurationSec: null);

        List<string> BuildDiskArgs() =>
            DirectMkvCacheHelper.BuildFfmpegArgs(
                ticket,
                resolved,
                dubTicket,
                preferEng,
                audioLang,
                partPath,
                isPipe: false,
                useDubVideo: syncDecision.UseDubVideo,
                includeAltAudio: syncDecision.IncludeAltAudio);

        if (IsNonZeroRangeRequest())
        {
            var rangeRemuxTask = DirectMkvCacheHelper.StartOrJoinBackgroundRemux(cacheKey, BuildDiskArgs, logger);
            try
            {
                var completed = await Task.WhenAny(rangeRemuxTask, Task.Delay(TimeSpan.FromSeconds(45), cancellationToken)).ConfigureAwait(false);
                if (completed == rangeRemuxTask)
                {
                    var readyPath = await rangeRemuxTask.ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(readyPath) && System.IO.File.Exists(readyPath))
                    {
                        return PhysicalFile(readyPath, "video/x-matroska", enableRangeProcessing: true);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            Response.Headers["Accept-Ranges"] = "none";
            return StatusCode(StatusCodes.Status416RangeNotSatisfiable);
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "video/x-matroska";
        Response.Headers["Accept-Ranges"] = "none";

        void QueueCurrentAndNextCache()
        {
            var remuxTask = DirectMkvCacheHelper.StartOrJoinBackgroundRemux(cacheKey, BuildDiskArgs, logger);
            if (onAfterCached is not null)
            {
                _ = remuxTask.ContinueWith(async t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion && !string.IsNullOrWhiteSpace(t.Result))
                    {
                        try
                        {
                            await onAfterCached().ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Post-cache callback failed for {CacheKey}", cacheKey);
                        }
                    }
                }, TaskScheduler.Default).Unwrap();
            }
        }

        var liveSw = Stopwatch.StartNew();
        await DirectMkvCacheHelper.StreamLiveAsync(
            includeDub => DirectMkvCacheHelper.BuildFfmpegArgs(
                ticket,
                resolved,
                includeDub ? dubTicket : null,
                preferEng && includeDub,
                audioLang,
                "pipe:1",
                isPipe: true,
                useDubVideo: includeDub && syncDecision.UseDubVideo,
                includeAltAudio: includeDub && syncDecision.IncludeAltAudio),
            dubTicket is not null,
            Response.Body,
            label,
            logger,
            cancellationToken,
            onLiveStarted: QueueCurrentAndNextCache).ConfigureAwait(false);

        if (liveSw.Elapsed > TimeSpan.FromSeconds(5) && !System.IO.File.Exists(cachePath))
        {
            QueueCurrentAndNextCache();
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
