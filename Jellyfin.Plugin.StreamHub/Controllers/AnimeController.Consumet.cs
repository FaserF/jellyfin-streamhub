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

        if (System.IO.File.Exists($"{cachePath}.part") &&
            !(Request.Headers.TryGetValue("Range", out var initRange) &&
              initRange.ToString().StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) &&
              !initRange.ToString().StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase)))
        {
            var inFlightTask = MkvRemuxHelper.EnsureConsumetMkvAsync(consumetUrl, provider, episodeId, cat, _logger, CancellationToken.None, ytDub, ytDubAudioUrl, _dynamicDirectResolver);
            try
            {
                var finished = await Task.WhenAny(inFlightTask, Task.Delay(TimeSpan.FromSeconds(8), cancellationToken)).ConfigureAwait(false);
                if (finished == inFlightTask)
                {
                    var readyPath = await inFlightTask.ConfigureAwait(false);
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
        }

        if (Request.Headers.TryGetValue("Range", out var rangeValues))
        {
            var rangeStr = rangeValues.ToString();
            if (rangeStr.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) &&
                !rangeStr.StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase))
            {
                // Wait briefly for in-flight MKV cache completion instead of redirecting MKV Range requests to an HLS playlist (which resets players to 0:00).
                var rangeRemuxTask = MkvRemuxHelper.EnsureConsumetMkvAsync(consumetUrl, provider, episodeId, cat, _logger, CancellationToken.None, ytDub, ytDubAudioUrl, _dynamicDirectResolver);
                try
                {
                    var rangeCompleted = await Task.WhenAny(rangeRemuxTask, Task.Delay(TimeSpan.FromSeconds(20), cancellationToken)).ConfigureAwait(false);
                    if (rangeCompleted == rangeRemuxTask)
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
                Response.Headers["Retry-After"] = "2";
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        // Stream live immediately with a single ffmpeg process (DirectStream-first via _dynamicDirectResolver),
        // and queue background caching of the current episode once live playback ends (or next episode if cached).
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "video/x-matroska";
        Response.Headers["Accept-Ranges"] = "none";
        Response.Headers["X-Accel-Buffering"] = "no";
        Response.Headers["Cache-Control"] = "no-store";
        var liveSw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
        await MkvRemuxHelper.StreamConsumetLiveMkvAsync(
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
                if (Config.EnableNextEpisodePrefetch)
                {
                    MkvDualAudioHelper.ScheduleNextEpisodePrefetch(consumetUrl, provider, episodeId, cat, ytBase, _logger, _dynamicDirectResolver);
                }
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

        if (liveSw.Elapsed > TimeSpan.FromSeconds(5) && !System.IO.File.Exists(cachePath) && !MkvRemuxHelper.IsInConsumetNegativeCache(provider, episodeId, cat))
        {
            _ = Task.Run(() => MkvRemuxHelper.EnsureConsumetMkvAsync(consumetUrl, provider, episodeId, cat, _logger, CancellationToken.None, ytDub, ytDubAudioUrl, _dynamicDirectResolver, isPrefetch: true));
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
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(episodeId) || string.IsNullOrWhiteSpace(asset) ||
            provider.Contains("..", StringComparison.Ordinal) || episodeId.Contains("..", StringComparison.Ordinal) ||
            asset.Contains("..", StringComparison.Ordinal))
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

        var upstreamUrl = $"{consumetBase}/anime/{Uri.EscapeDataString(provider)}/stream/{Uri.EscapeDataString(episodeId)}/{asset.TrimStart('/')}{upstreamQs}";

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
                using var cResp = await SharedProxyHttpClient.GetAsync(upstreamUrl, System.Net.Http.HttpCompletionOption.ResponseContentRead, cCts.Token).ConfigureAwait(false);
                if (cResp.IsSuccessStatusCode)
                {
                    var cBody = await cResp.Content.ReadAsStringAsync(cCts.Token).ConfigureAwait(false);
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
                _logger.LogDebug(ex, "ConsumetHls dual-audio probe failed (2.5s cap) for {Provider}/{Ep}; trying direct VPN.", provider, episodeId);
            }
        }

        var vpnProxyUrl = Config.VpnProxyUrl;
        if (isMasterPlaylist && Config.ConsumetDynamicDirectEnabled && !string.IsNullOrWhiteSpace(vpnProxyUrl))
        {
            // Direct VPN exit (zoko -> privado-vpn-media) for single-audio episodes or when consumet-proxy is slow/down.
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
                        var dBody = await dResp.Content.ReadAsStringAsync(dCts.Token).ConfigureAwait(false);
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
                    _logger.LogDebug(ex, "DirectProxy master fetch failed for {Provider}/{Ep}; falling back to consumet-proxy.", provider, episodeId);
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
            resp = await SharedProxyHttpClient.GetAsync(upstreamUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, reqCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("ConsumetHls upstream timeout for {Provider}/{Ep}/{Asset}", provider, episodeId, asset);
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
                    _logger.LogWarning("ConsumetHls upstream HTTP {Status} for {Provider}/{Ep}/{Asset}", (int)resp.StatusCode, provider, episodeId, asset);
                }

                return StatusCode((int)resp.StatusCode);
            }

            var isPlaylist = asset.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
            if (isPlaylist)
            {
                var body = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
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
