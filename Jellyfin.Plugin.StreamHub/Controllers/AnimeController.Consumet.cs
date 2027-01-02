using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Api;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public partial class AnimeController
{
    /// <summary>
    /// Remuxes a Consumet HLS stream + all proxied VTT subtitles into a cached, seekable Matroska (.mkv) file
    /// with full HTTP Range support and proper audio/subtitle language metadata.
    /// </summary>
    [HttpGet("Stream/consumet/{provider}/{episodeId}.mkv")]
    [HttpHead("Stream/consumet/{provider}/{episodeId}.mkv")]
    [AllowAnonymous]
    public async Task<IActionResult> StreamConsumetMkv(
        string provider,
        string episodeId,
        [FromQuery] string? category = null,
        [FromQuery] string? ytDub = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(episodeId) ||
            provider.Contains("..", StringComparison.Ordinal) || episodeId.Contains("..", StringComparison.Ordinal) ||
            (!string.IsNullOrWhiteSpace(ytDub) && (ytDub.Contains("..", StringComparison.Ordinal) || ytDub.Contains('/', StringComparison.Ordinal))))
        {
            return BadRequest();
        }

        var defaultCat = string.Equals(Config.ConsumetPreferredAudio, "sub", StringComparison.OrdinalIgnoreCase) ? "sub" : "dub";
        var cat = string.IsNullOrWhiteSpace(category)
            ? defaultCat
            : (string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub");
        var consumetUrl = string.IsNullOrWhiteSpace(Config.ConsumetApiUrl) ? "http://consumet-proxy:3000" : Config.ConsumetApiUrl!;
        var ytBase = string.IsNullOrWhiteSpace(Config.YouTubePluginBaseUrl) ? "http://127.0.0.1:8096" : Config.YouTubePluginBaseUrl.Trim().TrimEnd('/');
        var ytDubAudioUrl = !string.IsNullOrWhiteSpace(ytDub)
            ? $"{ytBase}/api/youtubePlugin/stream/{Uri.EscapeDataString(ytDub)}/audio.m4a"
            : null;
        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var cachePath = MkvRemuxHelper.GetConsumetCachePath(provider, episodeId, cat, ytDub);
        MkvDualAudioHelper.ClearPrefetchCooldown(provider, episodeId);
        if (System.IO.File.Exists(cachePath))
        {
            if (await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(cachePath, null, _logger, cancellationToken).ConfigureAwait(false))
            {
                if (Config.EnableNextEpisodePrefetch)
                {
                    MkvDualAudioHelper.ScheduleNextEpisodePrefetch(consumetUrl, provider, episodeId, cat, ytBase, _logger, _dynamicDirectResolver);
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

        // Fast-path when local cache disk is nearly full: redirect straight to zero-CPU HLS proxy.
        if (string.IsNullOrWhiteSpace(ytDub) &&
            !LocalDuplicateQuarantineHelper.HasSufficientFreeDiskSpace("/tmp/animekai-consumet-cache", 5L * 1024 * 1024 * 1024))
        {
            _logger.LogWarning("Cache disk below 5 GB free; redirecting {Provider}/{EpId} ({Cat}) to direct HLS proxy.", provider, episodeId, cat);
            return LocalRedirect($"/AnimeKai/ConsumetHls/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(episodeId)}/master.m3u8?category={Uri.EscapeDataString(cat)}");
        }

        var partPath = $"{cachePath}.part";
        var hasNonZeroRange = Request.Headers.TryGetValue("Range", out var rangeValues)
            && rangeValues.ToString().StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)
            && !rangeValues.ToString().StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase);

        void SchedulePrefetch()
        {
            if (Config.EnableNextEpisodePrefetch)
            {
                MkvDualAudioHelper.ScheduleNextEpisodePrefetch(consumetUrl, provider, episodeId, cat, ytBase, _logger, _dynamicDirectResolver);
            }
        }

        // Start or join ONE background ffmpeg remux writing to .part at full CDN speed (-c:v copy -c:a copy),
        // then tail the growing file with Range resume support instead of running duplicate/unseekable live pipes.
        var remuxTask = MkvRemuxHelper.GetInProgressTask(provider, episodeId, cat, ytDub)
            ?? MkvRemuxHelper.StartOrJoinBackgroundRemux(consumetUrl, provider, episodeId, cat, _logger, ytDub, ytDubAudioUrl, _dynamicDirectResolver);

        if (Config.EnableNextEpisodePrefetch)
        {
            _ = remuxTask.ContinueWith(
                t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion && !string.IsNullOrWhiteSpace(t.Result))
                    {
                        SchedulePrefetch();
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        // On cold start without Range or YouTube fan-dub, stream single-track audio live immediately while
        // the background remux builds the full dual-audio + subtitle seekable MKV on disk.
        // Dual-audio track switching on unseekable growing .part files stalls players (Accept-Ranges: none).
        if (hasNonZeroRange || !string.IsNullOrWhiteSpace(ytDub))
        {
            ProgressiveFileStreamer.TryParseRangeStart(Request.Headers.Range.ToString(), out var startOffset, out var endOffset);
            var streamedFromCache = await ProgressiveFileStreamer.StreamGrowingFileAsync(
                partPath,
                cachePath,
                remuxTask,
                Response,
                startOffset,
                endOffset,
                $"consumet:{provider}/{episodeId} ({cat})",
                _logger,
                cancellationToken,
                onStreamStarted: SchedulePrefetch,
                initialWait: TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            if (streamedFromCache)
            {
                return new EmptyResult();
            }

            if (System.IO.File.Exists(cachePath))
            {
                SchedulePrefetch();
                return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
            }
        }
        else if (!remuxTask.IsCompleted && !Response.HasStarted)
        {
            _logger.LogInformation("Serving single-track live Matroska stream for cold start {Provider}/{EpId} ({Cat}) while background dual-audio cache warms up.", provider, episodeId, cat);
        }

        if (hasNonZeroRange)
        {
            _logger.LogWarning(
                "Returning 503 for non-zero Range on warming Consumet MKV {Provider}/{EpId} ({Cat}, range={Range}, remuxDone={Done}, partExists={PartExists})",
                LogSanitizer.Sanitize(provider),
                LogSanitizer.Sanitize(episodeId),
                LogSanitizer.Sanitize(cat),
                LogSanitizer.Sanitize(rangeValues.ToString()),
                remuxTask.IsCompleted,
                System.IO.File.Exists(partPath));
            Response.Headers["Accept-Ranges"] = "none";
            Response.Headers["Retry-After"] = "2";
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        // Fallback to live pipe only if the disk remux failed before writing initial headers.
        // Do NOT commit HTTP 200 / video headers until upstream actually produces bytes.
        var wroteAny = false;
        try
        {
            wroteAny = await MkvRemuxHelper.StreamConsumetLiveMkvAsync(
                consumetUrl,
                provider,
                episodeId,
                cat,
                Response.Body,
                _logger,
                cancellationToken,
                ytDubAudioUrl,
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

                    SchedulePrefetch();
                },
                dynamicResolver: _dynamicDirectResolver).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || Response.HasStarted)
        {
            _logger.LogDebug("Client disconnected from live Consumet stream {Provider}/{EpId}", provider, episodeId);
        }
        catch (IOException) when (Response.HasStarted)
        {
            _logger.LogDebug("Socket closed during live Consumet stream {Provider}/{EpId}", provider, episodeId);
        }

        if (!wroteAny && !Response.HasStarted)
        {
            _logger.LogWarning("Consumet stream produced no data for {Provider}/{EpId} ({Cat}); returning 502 instead of empty 200.", provider, episodeId, cat);
            Response.Headers["Accept-Ranges"] = "none";
            Response.Headers["Cache-Control"] = "no-store";
            return StatusCode(StatusCodes.Status502BadGateway);
        }

        return new EmptyResult();
    }

    /// <summary>
    /// Proxies Consumet HLS playlists, segments, and VTT subtitles directly through Jellyfin with zero ffmpeg CPU
    /// so clients get instant playback start, native VOD seeking, and dual-audio HLS support.
    /// </summary>
    [HttpGet("ConsumetHls/{provider}/{episodeId}/{**asset}")]
    [HttpHead("ConsumetHls/{provider}/{episodeId}/{**asset}")]
    [AllowAnonymous]
    public async Task<IActionResult> ProxyConsumetHls(
        string provider,
        string episodeId,
        string asset,
        CancellationToken cancellationToken = default)
    {
        if (!IsSafePathToken(provider) || !IsSafePathToken(episodeId) ||
            !TryNormalizeRelativeAssetPath(asset, out var escapedAsset))
        {
            return BadRequest();
        }

        var consumetBase = (string.IsNullOrWhiteSpace(Config.ConsumetApiUrl) ? "http://consumet-proxy:3000" : Config.ConsumetApiUrl!).TrimEnd('/');
        var reqCategory = Request.Query.TryGetValue("category", out var qCatVal) ? qCatVal.ToString() : Config.ConsumetPreferredAudio;
        var normCat = string.Equals(reqCategory, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var upstreamQs = Request.QueryString.HasValue ? Request.QueryString.Value! : string.Empty;
        if (!Request.Query.ContainsKey("category"))
        {
            var sep = string.IsNullOrEmpty(upstreamQs) ? "?" : "&";
            upstreamQs = $"{upstreamQs}{sep}category={Uri.EscapeDataString(normCat)}";
        }

        var upstreamUrl = $"{consumetBase}/anime/{Uri.EscapeDataString(provider)}/stream/{Uri.EscapeDataString(episodeId)}/{escapedAsset}{upstreamQs}";

        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["X-Accel-Buffering"] = "no";

        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = asset.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                ? "application/vnd.apple.mpegurl"
                : asset.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase)
                    ? "text/vtt; charset=utf-8"
                    : "video/mp2t";
            return Ok();
        }

        var cleanAsset = asset.TrimStart('/');
        if (string.Equals(cleanAsset, "sub_0.m3u8", StringComparison.OrdinalIgnoreCase))
        {
            Response.Headers["Cache-Control"] = "public, max-age=3600";
            var subPlaylist = MkvRemuxHelper.BuildSubtitleMediaPlaylist(provider, episodeId);
            return Content(subPlaylist, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
        }

        var isMasterPlaylist = string.Equals(cleanAsset, "master.m3u8", StringComparison.OrdinalIgnoreCase);
        var masterCacheKey = $"{provider}|{episodeId}|{normCat}";
        if (isMasterPlaylist && _masterPlaylistCache.TryGetValue(masterCacheKey, out var cachedMaster) && cachedMaster.ExpiresUtc > DateTime.UtcNow)
        {
            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            return Content(cachedMaster.Body, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
        }

        string? singleAudioConsumetFallback = null;
        if (isMasterPlaylist)
        {
            // Fast 2.5s probe of consumet-proxy FIRST: when it returns demuxed dual-audio (#EXT-X-MEDIA:TYPE=AUDIO),
            // prefer it so players get properly labeled English/Japanese tracks instead of muxed single-audio "und".
            try
            {
                using var cCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cCts.CancelAfter(TimeSpan.FromSeconds(2.5));
                using var cResp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                    SharedProxyHttpClient,
                    upstreamUrl,
                    System.Net.Http.HttpCompletionOption.ResponseContentRead,
                    cCts.Token).ConfigureAwait(false);
                if (cResp.IsSuccessStatusCode)
                {
                    var cBytes = await ReadBytesCappedAsync(cResp.Content, MaxBufferedAssetBytes, cCts.Token).ConfigureAwait(false);
                    var cBody = cBytes is not null ? System.Text.Encoding.UTF8.GetString(cBytes) : string.Empty;
                    if (cBody.Contains("#EXTM3U", StringComparison.Ordinal))
                    {
                        using var subCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        subCts.CancelAfter(TimeSpan.FromSeconds(2));
                        var hasSub = await HasConsumetSubtitleAsync(consumetBase, provider, episodeId, subCts.Token).ConfigureAwait(false);
                        var rewritten = MkvRemuxHelper.RewriteConsumetHlsPlaylist(cBody, consumetBase, provider, episodeId, normCat, preferGerman: true, hasEnglishSubtitle: hasSub);
                        if (rewritten.Contains("#EXT-X-MEDIA:TYPE=AUDIO", StringComparison.OrdinalIgnoreCase))
                        {
                            _masterPlaylistCache[masterCacheKey] = (DateTime.UtcNow.AddSeconds(120), rewritten);
                            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                            return Content(rewritten, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
                        }

                        singleAudioConsumetFallback = rewritten;
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or IOException)
            {
                _logger.LogDebug(ex, "ConsumetHls dual-audio probe failed (2.5s cap) for {Provider}/{Ep}; trying direct VPN.", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId));
            }
        }

        var vpnProxyUrl = Config.VpnProxyUrl;
        if (isMasterPlaylist && Config.ConsumetDynamicDirectEnabled && !string.IsNullOrWhiteSpace(vpnProxyUrl))
        {
            // Direct VPN exit via configured VpnProxyUrl for single-audio episodes or when upstream proxy is slow/down.
            var direct = await _dynamicDirectResolver.TryResolveAsync(provider, episodeId, normCat, cancellationToken, includeAlternate: false).ConfigureAwait(false);
            if (direct is not null && MkvRemuxHelper.IsAllowedDirectProxyHost(direct.Primary.Url.Host))
            {
                try
                {
                    using var dCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    dCts.CancelAfter(TimeSpan.FromSeconds(8));
                    var dHttp = GetPooledProxyHttpClient(vpnProxyUrl);
                    using var dReq = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, direct.Primary.Url);
                    foreach (var (hk, hv) in direct.Primary.Headers)
                    {
                        dReq.Headers.TryAddWithoutValidation(hk, hv);
                    }

                    using var dResp = await dHttp.SendAsync(dReq, System.Net.Http.HttpCompletionOption.ResponseContentRead, dCts.Token).ConfigureAwait(false);
                    if (dResp.IsSuccessStatusCode)
                    {
                        var dBytes = await ReadBytesCappedAsync(dResp.Content, MaxBufferedAssetBytes, dCts.Token).ConfigureAwait(false);
                        var dBody = dBytes is not null ? System.Text.Encoding.UTF8.GetString(dBytes) : string.Empty;
                        if (dBody.Contains("#EXTM3U", StringComparison.Ordinal))
                        {
                            var refHdr = direct.Primary.Headers.TryGetValue("Referer", out var rv) ? rv : "https://zokoanime.video/";
                            var dRewritten = MkvRemuxHelper.RewriteDirectHlsPlaylist(dBody, direct.Primary.Url.ToString(), refHdr);
                            using var subCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            subCts.CancelAfter(TimeSpan.FromSeconds(2));
                            if (await HasConsumetSubtitleAsync(consumetBase, provider, episodeId, subCts.Token).ConfigureAwait(false))
                            {
                                dRewritten = MkvRemuxHelper.InjectEnglishSubtitle(dRewritten, provider, episodeId);
                            }

                            _masterPlaylistCache[masterCacheKey] = (DateTime.UtcNow.AddSeconds(60), dRewritten);
                            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                            return Content(dRewritten, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
                        }
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or IOException)
                {
                    _logger.LogDebug(ex, "DirectProxy master fetch failed for {Provider}/{Ep}; falling back to consumet-proxy.", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId));
                }
            }
        }

        if (isMasterPlaylist && singleAudioConsumetFallback is not null)
        {
            _masterPlaylistCache[masterCacheKey] = (DateTime.UtcNow.AddSeconds(120), singleAudioConsumetFallback);
            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            return Content(singleAudioConsumetFallback, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
        }

        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reqCts.CancelAfter(TimeSpan.FromSeconds(asset.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ? 6 : 12));
        System.Net.Http.HttpResponseMessage resp;
        try
        {
            resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                SharedProxyHttpClient,
                upstreamUrl,
                System.Net.Http.HttpCompletionOption.ResponseHeadersRead,
                reqCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("ConsumetHls upstream timeout for {Provider}/{Ep}/{Asset}", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(asset));
            return StatusCode(StatusCodes.Status504GatewayTimeout);
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode is 403 or 410)
                {
                    _masterPlaylistCache.TryRemove(masterCacheKey, out _);
                    _masterPlaylistCache.TryRemove($"{provider}|{episodeId}|sub", out _);
                    _masterPlaylistCache.TryRemove($"{provider}|{episodeId}|dub", out _);
                }

                if ((int)resp.StatusCode is 403 or 429 or >= 500)
                {
                    _logger.LogWarning("ConsumetHls upstream HTTP {Status} for {Provider}/{Ep}/{Asset}", (int)resp.StatusCode, LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(asset));
                }

                return StatusCode((int)resp.StatusCode);
            }

            var isPlaylist = asset.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
            if (isPlaylist)
            {
                var pBytes = await ReadBytesCappedAsync(resp.Content, MaxBufferedAssetBytes, reqCts.Token).ConfigureAwait(false);
                if (pBytes is null)
                {
                    return StatusCode(StatusCodes.Status502BadGateway);
                }

                var body = System.Text.Encoding.UTF8.GetString(pBytes);
                var rewritten = MkvRemuxHelper.RewriteConsumetHlsPlaylist(body, consumetBase, provider, episodeId, reqCategory, preferGerman: true);
                if (isMasterPlaylist && rewritten.Contains("#EXTM3U", StringComparison.Ordinal))
                {
                    _masterPlaylistCache[masterCacheKey] = (DateTime.UtcNow.AddSeconds(120), rewritten);
                }

                Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                return Content(rewritten, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
            }

            var contentType = asset.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase)
                ? "text/vtt; charset=utf-8"
                : resp.Content.Headers.ContentType?.ToString() ?? "video/mp2t";
            Response.ContentType = contentType;
            if (resp.Content.Headers.ContentLength is { } len)
            {
                Response.ContentLength = len;
            }

            Response.Headers["Accept-Ranges"] = "bytes";
            await using var stream = await resp.Content.ReadAsStreamAsync(reqCts.Token).ConfigureAwait(false);
            await stream.CopyToAsync(Response.Body, 65536, cancellationToken).ConfigureAwait(false);
            return new EmptyResult();
        }
    }

}
