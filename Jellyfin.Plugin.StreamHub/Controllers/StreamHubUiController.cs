using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Serves modular repo-template jellyfin-ui assets for StreamHub configuration pages.
/// </summary>
[ApiController]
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
            "ui-core-dialogs.js" => "application/javascript; charset=utf-8",
            "ui-core-lit.js" => "application/javascript; charset=utf-8",
            "ui-core-reactive.js" => "application/javascript; charset=utf-8",
            "ui-core-shell.js" => "application/javascript; charset=utf-8",
            "ui-core-theme.js" => "application/javascript; charset=utf-8",
            "ui-core-widgets.js" => "application/javascript; charset=utf-8",
            "jellyfin-ui.js" => "application/javascript; charset=utf-8",
            "config-page-load.js" => "application/javascript; charset=utf-8",
            "config-page-save.js" => "application/javascript; charset=utf-8",
            "config-page-actions.js" => "application/javascript; charset=utf-8",
            "config-section-providers.html" => "text/html; charset=utf-8",
            "config-section-sync.html" => "text/html; charset=utf-8",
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
}
