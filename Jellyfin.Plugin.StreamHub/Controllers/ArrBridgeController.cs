using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Exposes Newznab indexer and SABnzbd download-client emulation endpoints for Prowlarr, Sonarr, and Radarr.
/// </summary>
[ApiController]
[Route("StreamHub")]
[Route("AnimeKai")]
public class ArrBridgeController : ControllerBase
{
    private static readonly HttpClient SharedLocalNzbHttpClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly HttpClient SharedExternalNzbHttpClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = AnimeController.SafePublicConnectCallbackAsync
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly NewznabIndexerService _newznab;
    private readonly AnimeDownloadEmulationService _downloadService;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArrBridgeController"/> class.
    /// </summary>
    public ArrBridgeController(NewznabIndexerService newznab, AnimeDownloadEmulationService downloadService)
    {
        _newznab = newznab;
        _downloadService = downloadService;
    }

    private static PluginConfiguration EnsureConfig()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (string.IsNullOrWhiteSpace(cfg.ArrApiKey))
        {
            cfg.ArrApiKey = Guid.NewGuid().ToString("N");
            Plugin.Instance?.SaveConfiguration();
        }

        return cfg;
    }

    private string? ResolveApiKey(string? queryApiKey)
    {
        if (!string.IsNullOrWhiteSpace(queryApiKey))
        {
            return queryApiKey;
        }

        if (HttpContext?.Items.TryGetValue(ArrBridgeApiKeyRewriteStartupFilter.ArrApiKeyItemKey, out var item) == true &&
            item is string rewritten &&
            !string.IsNullOrWhiteSpace(rewritten))
        {
            return rewritten;
        }

        return null;
    }

    internal static bool IsApiKeyAuthorized(string? apikey, PluginConfiguration cfg)
    {
        if (!cfg.EnableArrIndexer || string.IsNullOrWhiteSpace(cfg.ArrApiKey) || string.IsNullOrWhiteSpace(apikey))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(apikey.Trim()),
            Encoding.UTF8.GetBytes(cfg.ArrApiKey.Trim()));
    }

    internal static bool IsSameHostNewznabUri(Uri uri, HostString requestHost)
    {
        if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !requestHost.HasValue)
        {
            return false;
        }

        if (!string.Equals(uri.Host, requestHost.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (requestHost.Port.HasValue ? uri.Port != requestHost.Port.Value : !uri.IsDefaultPort)
        {
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        return string.Equals(path, "/StreamHub/Newznab", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(path, "/AnimeKai/Newznab", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAuthorized(string? apikey, PluginConfiguration cfg) =>
        IsApiKeyAuthorized(apikey, cfg);

    /// <summary>
    /// Newznab-compatible endpoint (?t=caps|tvsearch|movie|search|get).
    /// </summary>
    [HttpGet("Newznab")]
    [AllowAnonymous]
    public async Task<IActionResult> Newznab(
        [FromQuery] string? t = "caps",
        [FromQuery] string? apikey = null,
        [FromQuery] string? q = null,
        [FromQuery] string? tvdbid = null,
        [FromQuery] string? imdbid = null,
        [FromQuery] string? tmdbid = null,
        [FromQuery] int? season = null,
        [FromQuery] int? ep = null,
        [FromQuery] string? id = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = EnsureConfig();
        if (!cfg.EnableArrIndexer)
        {
            return NotFound();
        }

        var mode = (t ?? "caps").ToLowerInvariant();
        if (mode == "caps")
        {
            return Content(_newznab.BuildCapsXml(), "application/xml", Encoding.UTF8);
        }

        if (!IsAuthorized(ResolveApiKey(apikey), cfg))
        {
            return Unauthorized(new { error = "Invalid or missing AnimeKai ArrApiKey." });
        }

        if (mode == "get")
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return BadRequest();
            }

            var nzbXml = _newznab.BuildSyntheticNzb(id);
            return File(Encoding.UTF8.GetBytes(nzbXml), "application/x-nzb", "AnimeKai-Release.nzb");
        }

        var reqBase = $"{Request.Scheme}://{Request.Host}";
        try
        {
            var rssXml = await _newznab.SearchAsync(
                mode,
                q,
                tvdbid,
                imdbid,
                tmdbid,
                season,
                ep,
                reqBase,
                cfg.ArrApiKey,
                cfg,
                cancellationToken).ConfigureAwait(false);

            return Content(rssXml, "application/xml", Encoding.UTF8);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
        catch (OperationCanceledException)
        {
            return Content(NewznabIndexerService.BuildEmptyRssXml(), "application/xml", Encoding.UTF8);
        }
    }

    /// <summary>
    /// SABnzbd-compatible API endpoint for Sonarr v4 and Radarr v5.
    /// </summary>
    [HttpGet("Sabnzbd/api")]
    [HttpPost("Sabnzbd/api")]
    [AllowAnonymous]
    public async Task<IActionResult> SabnzbdApi(
        [FromQuery] string? mode = null,
        [FromQuery] string? apikey = null,
        [FromQuery] string? name = null,
        [FromQuery] string? cat = null,
        [FromQuery] string? category = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = EnsureConfig();
        if (!cfg.EnableArrIndexer)
        {
            return NotFound();
        }

        var op = (mode ?? Request.Form["mode"].ToString()).ToLowerInvariant();
        if (op == "version")
        {
            return Ok(new { version = "4.2.0" });
        }

        var key = ResolveApiKey(apikey) ?? (Request.HasFormContentType ? Request.Form["apikey"].ToString() : null);
        if (!IsAuthorized(key, cfg))
        {
            return Unauthorized(new { status = false, error = "API Key Incorrect" });
        }

        switch (op)
        {
            case "get_config":
                return Ok(_downloadService.GetSabConfig(cfg));
            case "queue":
            {
                var qCat = category ?? cat ?? (Request.HasFormContentType
                    ? (Request.Form["category"].ToString() is { Length: > 0 } fc ? fc : Request.Form["cat"].ToString())
                    : null);
                return Ok(_downloadService.GetQueue(qCat));
            }
            case "history":
            {
                var hCat = category ?? cat ?? (Request.HasFormContentType
                    ? (Request.Form["category"].ToString() is { Length: > 0 } fc ? fc : Request.Form["cat"].ToString())
                    : null);
                return Ok(_downloadService.GetHistory(hCat));
            }
            case "addurl":
            {
                var url = name ?? (Request.HasFormContentType ? Request.Form["name"].ToString() : null);
                if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var nzbUri))
                {
                    return BadRequest(new { status = false, error = "Invalid or missing URL" });
                }

                HttpClient client;
                if (IsSameHostNewznabUri(nzbUri, Request.Host))
                {
                    client = SharedLocalNzbHttpClient;
                }
                else if (await AnimeController.IsSafePublicHttpsUriAsync(nzbUri, cancellationToken).ConfigureAwait(false))
                {
                    client = SharedExternalNzbHttpClient;
                }
                else
                {
                    return BadRequest(new { status = false, error = "Disallowed NZB URL" });
                }

                using var resp = await client.GetAsync(nzbUri, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return StatusCode((int)resp.StatusCode, new { status = false, error = "Failed to fetch NZB URL" });
                }

                var nzbXml = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var nzoId = _downloadService.TryEnqueueNzb(nzbXml, cat, cfg);
                if (nzoId == null)
                {
                    return BadRequest(new { status = false, error = "Only StreamHub synthetic NZBs are supported" });
                }

                return Ok(new { status = true, nzo_ids = new[] { nzoId } });
            }
            case "addfile":
            {
                if (!Request.HasFormContentType || Request.Form.Files.Count == 0)
                {
                    return BadRequest(new { status = false, error = "Missing NZB file" });
                }

                using var reader = new StreamReader(Request.Form.Files[0].OpenReadStream(), Encoding.UTF8);
                var nzbXml = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                var formCat = cat ?? Request.Form["cat"].ToString();
                var nzoId = _downloadService.TryEnqueueNzb(nzbXml, formCat, cfg);
                if (nzoId == null)
                {
                    return BadRequest(new { status = false, error = "Only StreamHub synthetic NZBs are supported" });
                }

                return Ok(new { status = true, nzo_ids = new[] { nzoId } });
            }
            default:
                return Ok(new { status = true });
        }
    }
}
