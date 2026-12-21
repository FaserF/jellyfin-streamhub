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
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Net.Http.HttpClient> ProxyClientCache = new(StringComparer.OrdinalIgnoreCase);

    private static System.Net.Http.HttpClient GetPooledProxyHttpClient(string? proxyUrl)
    {
        var key = string.IsNullOrWhiteSpace(proxyUrl) ? "__direct__" : proxyUrl.Trim();
        return ProxyClientCache.GetOrAdd(key, k =>
        {
            if (k == "__direct__")
            {
                return new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    ConnectTimeout = TimeSpan.FromSeconds(10),
                    EnableMultipleHttp2Connections = true
                }) { Timeout = TimeSpan.FromSeconds(20) };
            }

            return new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler
            {
                Proxy = new System.Net.WebProxy(k),
                UseProxy = true,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(10),
                EnableMultipleHttp2Connections = true
            }) { Timeout = TimeSpan.FromSeconds(20) };
        });
    }

    /// <summary>
    /// Proxies allowlisted direct anime HLS playlists and segments through the configured VPN proxy
    /// to bypass origin Cloudflare 403 and datacenter 429 limits with zero ffmpeg CPU.
    /// </summary>
    [HttpGet("DirectProxy")]
    [HttpHead("DirectProxy")]
    [HttpGet("DirectProxy/{extName}")]
    [HttpHead("DirectProxy/{extName}")]
    [AllowAnonymous]
    public async Task<IActionResult> ProxyDirectHlsAsset(
        [FromQuery] string u,
        [FromQuery(Name = "ref")] string? referer = null,
        string? extName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(u) || !Uri.TryCreate(u, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !MkvRemuxHelper.IsAllowedDirectProxyHost(uri.Host))
        {
            return BadRequest();
        }

        var safeRef = !string.IsNullOrWhiteSpace(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri) && refUri.Scheme == Uri.UriSchemeHttps
            ? refUri.AbsoluteUri
            : "https://zokoanime.video/";
        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["X-Accel-Buffering"] = "no";

        var isPlaylist = uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = isPlaylist ? "application/vnd.apple.mpegurl" : "video/mp2t";
            return Ok();
        }

        var directCacheKey = $"{uri}|{safeRef}";
        if (isPlaylist && _directPlaylistCache.TryGetValue(directCacheKey, out var cachedDirectList) && cachedDirectList.ExpiresUtc > DateTime.UtcNow)
        {
            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            return Content(cachedDirectList.Body, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
        }

        var http = GetPooledProxyHttpClient(Config.VpnProxyUrl);
        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, uri);
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        req.Headers.TryAddWithoutValidation("Referer", safeRef);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(isPlaylist ? 8 : 15));
        System.Net.Http.HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("DirectProxy upstream timeout for {Host}{Path}", uri.Host, uri.AbsolutePath);
            return StatusCode(StatusCodes.Status504GatewayTimeout);
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("DirectProxy upstream HTTP {Status} for {Host}{Path}", (int)resp.StatusCode, uri.Host, uri.AbsolutePath);
                return StatusCode((int)resp.StatusCode);
            }

            if (isPlaylist)
            {
                var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var rewritten = MkvRemuxHelper.RewriteDirectHlsPlaylist(body, uri.ToString(), safeRef);
                if (rewritten.Contains("#EXTM3U", StringComparison.Ordinal))
                {
                    _directPlaylistCache[directCacheKey] = (DateTime.UtcNow.AddSeconds(120), rewritten);
                }

                Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                return Content(rewritten, "application/vnd.apple.mpegurl", System.Text.Encoding.UTF8);
            }

            // Some CDNs disguise MPEG-TS segments as .ts.jpg — always report video/mp2t for HLS players.
            Response.ContentType = "video/mp2t";
            if (resp.Content.Headers.ContentLength is { } len)
            {
                Response.ContentLength = len;
            }

            Response.Headers["Cache-Control"] = "public, max-age=3600";
            try
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                await stream.CopyToAsync(Response.Body, 65536, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // client disconnected mid-segment
            }

            return new EmptyResult();
        }
    }

    private async Task<bool> HasConsumetSubtitleAsync(string consumetBase, string provider, string episodeId, CancellationToken cancellationToken)
    {
        try
        {
            var subUrl = $"{consumetBase}/anime/{Uri.EscapeDataString(provider)}/stream/{Uri.EscapeDataString(episodeId)}/sub_0.vtt?category=sub";
            using var sCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            sCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, subUrl);
            using var resp = await SharedProxyHttpClient.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, sCts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Proxies Consumet VTT subtitle tracks through Jellyfin so clients never hit CORS or CDN blocks.
    /// </summary>
    [HttpGet("ConsumetSub")]
    [AllowAnonymous]
    public async Task<IActionResult> ProxyConsumetSubtitle([FromQuery] string url, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return BadRequest();
        }

        using var resp = await SharedProxyHttpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return StatusCode((int)resp.StatusCode);
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        Response.Headers["Access-Control-Allow-Origin"] = "*";
        return File(bytes, "text/vtt; charset=utf-8");
    }

    /// <summary>
    /// Proxies Re:Zero HLS playlists and segments through Jellyfin so clients never hit CORS-blocked direct origins.
    /// </summary>
    [HttpGet("HlsProxy/{**path}")]
    [AllowAnonymous]
    public async Task<IActionResult> ProxyRezeroHls(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("..", StringComparison.Ordinal))
        {
            return BadRequest();
        }

        var upstreamUrl = $"https://media.rezeroperfect.run/{path.TrimStart('/')}{Request.QueryString}";
        using var resp = await SharedProxyHttpClient.GetAsync(upstreamUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return StatusCode((int)resp.StatusCode);
        }

        Response.Headers["Access-Control-Allow-Origin"] = "*";
        var contentType = resp.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return File(bytes, contentType);
    }

    /// <summary>
    /// Request body for POST /AnimeKai/Request.
    /// </summary>
    public sealed class StreamRequestDto
    {
        /// <summary>Gets or sets the media title.</summary>
        public string Title { get; set; } = string.Empty;
        /// <summary>Gets or sets the optional slug.</summary>
        public string? Slug { get; set; }
        /// <summary>Gets or sets the optional TMDB ID for Seerr notifications.</summary>
        public int? TmdbId { get; set; }
        /// <summary>Gets or sets the optional target provider (e.g. consumet, mediathek, moviestv).</summary>
        public string? Provider { get; set; }
        /// <summary>Gets or sets the optional media type (e.g. tv, movie).</summary>
        public string? MediaType { get; set; }
    }

    /// <summary>
    /// Fetches latest release updates and changelog.
    /// </summary>
    [HttpGet("Updates")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<object>> GetUpdates(CancellationToken cancellationToken)
    {
        var updates = await _rezeroApiClient.GetUpdatesAsync(cancellationToken).ConfigureAwait(false);
        return Ok(updates?.Updates ?? new());
    }

    /// <summary>
    /// Triggers an immediate synchronization run across all enabled providers, or a specific provider.
    /// </summary>
    [HttpPost("Sync")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<object>> TriggerSync([FromQuery] string? provider = null, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Manual sync triggered via REST API (Filter: {Provider})...", provider ?? "All");
        try
        {
            var result = await _syncService.SyncAllAsync(provider, cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                Success = result.Success,
                Message = result.Message,
                Count = result.TotalEpisodesSynced,
                Providers = result.ProviderResults
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Manual sync triggered via REST API failed.");
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                Success = false,
                Message = $"Sync failed: {ex.Message}",
                Error = ex.ToString()
            });
        }
    }
}
