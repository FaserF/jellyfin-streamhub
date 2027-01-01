using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Serves modular repo-template jellyfin-ui assets for StreamHub configuration pages.
/// </summary>
[ApiController]
[Route("StreamHub/ui")]
[Route("AnimeKai/ui")]
public class StreamHubUiController : ControllerBase
{
    [HttpGet("{asset}")]
    [AllowAnonymous]
    public ActionResult GetUiAsset(string asset)
    {
        var contentType = asset switch
        {
            "faserf-tokens.css" => "text/css; charset=utf-8",
            "faserf-themes.css" => "text/css; charset=utf-8",
            "faserf-base.css" => "text/css; charset=utf-8",
            "ui-core.css" => "text/css; charset=utf-8",
            "faserf-jellyfin-ui.css" => "text/css; charset=utf-8",
            "config-page.css" => "text/css; charset=utf-8",
            "ui-core.js" => "application/javascript; charset=utf-8",
            "jellyfin-ui.js" => "application/javascript; charset=utf-8",
            "config-page-load.js" => "application/javascript; charset=utf-8",
            "config-page-save.js" => "application/javascript; charset=utf-8",
            "config-page-actions.js" => "application/javascript; charset=utf-8",
            "config-page-rec-prefs.js" => "application/javascript; charset=utf-8",
            "config-section-providers.html" => "text/html; charset=utf-8",
            "config-section-sync.html" => "text/html; charset=utf-8",
            "config-section-recommendations.html" => "text/html; charset=utf-8",
            "config-section-newsletter.html" => "text/html; charset=utf-8",
            "config-section-extras.html" => "text/html; charset=utf-8",
            _ => null
        };
        if (contentType == null)
        {
            return NotFound();
        }

        var resName = $"{typeof(Plugin).Namespace}.Configuration.ui.{asset}";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
        if (stream == null)
        {
            return NotFound();
        }

        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), contentType);
    }

    [HttpGet("fonts/{fileName}")]
    [AllowAnonymous]
    public ActionResult GetUiFont(string fileName)
    {
        var allowed = fileName is "ibm-plex-sans-latin-var.woff2"
            or "ibm-plex-mono-latin-400.woff2"
            or "ibm-plex-mono-latin-500.woff2";
        if (!allowed)
        {
            return NotFound();
        }

        var resName = $"{typeof(Plugin).Namespace}.Configuration.ui.fonts.{fileName}";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
        if (stream == null)
        {
            return NotFound();
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
        return File(ms.ToArray(), "font/woff2");
    }
}
