using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.CloudStream;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Virtual;
using MediaBrowser.Common.Api;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Universal CloudStream gateway, on-demand HTTPS MKV download, and tracker sync endpoints.
/// </summary>
[ApiController]
[Route("StreamHub/CloudStream")]
[Route("AnimeKai/CloudStream")]
[Authorize]
public class CloudStreamController : ControllerBase
{
    private readonly CloudStreamGatewayClient _gateway;
    private readonly TrackerSyncService _tracker;
    private readonly AnimeVirtualStore? _virtualStore;
    private readonly ILogger<CloudStreamController> _logger;

    public CloudStreamController(
        CloudStreamGatewayClient gateway,
        TrackerSyncService tracker,
        ILogger<CloudStreamController> logger,
        AnimeVirtualStore? virtualStore = null)
    {
        _gateway = gateway;
        _tracker = tracker;
        _logger = logger;
        _virtualStore = virtualStore;
    }

    [HttpGet("Search")]
    public async Task<IActionResult> Search([FromQuery] string q, [FromQuery] string type = "all", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q)) return BadRequest(new { error = "Missing query q" });
        var results = await _gateway.SearchAsync(q, type, ct).ConfigureAwait(false);
        return Ok(new { query = q, results });
    }

    [HttpPost("Download")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> Download([FromBody] OnDemandDownloadRequest request, CancellationToken ct = default)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg == null || !cfg.EnableOnDemandDownload)
        {
            return StatusCode(403, new { error = "On-demand download is disabled in plugin configuration." });
        }

        if (string.IsNullOrWhiteSpace(request.Provider) || string.IsNullOrWhiteSpace(request.EpisodeId) || string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest(new { error = "Provider, EpisodeId, and Title are required." });
        }

        var watch = await _gateway.WatchEpisodeAsync(request.Provider, request.EpisodeId, request.MediaId, ct).ConfigureAwait(false);
        var source = watch?.Sources.FirstOrDefault();
        if (source == null || !Uri.TryCreate(source.Url, UriKind.Absolute, out var srcUri) ||
            !await AnimeController.IsSafePublicHttpsUriAsync(srcUri, ct).ConfigureAwait(false))
        {
            return NotFound(new { error = "No valid public HTTPS stream source found." });
        }

        var baseDir = !string.IsNullOrWhiteSpace(cfg.OnDemandDownloadPath)
            ? cfg.OnDemandDownloadPath
            : Path.Combine(Path.GetTempPath(), "animekai-downloads");
        var fullBaseDir = Path.GetFullPath(baseDir);
        Directory.CreateDirectory(fullBaseDir);

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = string.Concat(request.Title.Where(c => !invalid.Contains(c) && c is not ('"' or '\'' or '/' or '\\' or '\0') && !char.IsControl(c)))
            .Replace("..", string.Empty, StringComparison.Ordinal)
            .Trim()
            .Trim('.');
        var safeName = string.IsNullOrWhiteSpace(cleaned) ? "download" : cleaned;
        var outputPath = Path.GetFullPath(Path.Combine(fullBaseDir, $"{safeName}.mkv"));
        var basePrefix = fullBaseDir.EndsWith(Path.DirectorySeparatorChar) ? fullBaseDir : fullBaseDir + Path.DirectorySeparatorChar;
        if (!outputPath.StartsWith(basePrefix, StringComparison.Ordinal))
        {
            return BadRequest(new { error = "Invalid download title." });
        }

        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-protocol_whitelist");
        psi.ArgumentList.Add("https,tls,tcp,crypto");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(srcUri.AbsoluteUri);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("copy");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("matroska");
        psi.ArgumentList.Add(outputPath);

        using var proc = Process.Start(psi);
        if (proc == null) return StatusCode(500, new { error = "Failed to start ffmpeg" });
        using var dlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        dlCts.CancelAfter(TimeSpan.FromMinutes(30));
        var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await proc.WaitForExitAsync(dlCts.Token).ConfigureAwait(false);
        }
        finally
        {
            if (!proc.HasExited)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Already exited
                }
            }
        }

        var err = await stderrTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            _logger.LogWarning("ffmpeg download failed ({Code}): {Err}", proc.ExitCode, err);
            return StatusCode(502, new { error = "ffmpeg remux failed", exitCode = proc.ExitCode });
        }

        return Ok(new { status = "downloaded", path = outputPath });
    }

    [HttpPost("Tracker/Scrobble")]
    public async Task<IActionResult> Scrobble([FromQuery] string title, [FromQuery] int episode = 1, CancellationToken ct = default)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg == null || !cfg.EnableTrackerSync)
        {
            return StatusCode(403, new { error = "Tracker sync is disabled in plugin configuration." });
        }
        await _tracker.ScrobbleEpisodeAsync(cfg, title, episode, ct).ConfigureAwait(false);
        return Ok(new { status = "scrobbled", title, episode });
    }

    [HttpGet("Sections/{sectionId}")]
    public async Task<IActionResult> GetHomeSectionItems([FromRoute] string sectionId, CancellationToken ct = default)
    {
        if (_virtualStore == null)
        {
            return Ok(new QueryResult<BaseItemDto>(Array.Empty<BaseItemDto>()));
        }

        var (type, category) = sectionId switch
        {
            "anime-airing" => ("anime", "airing"),
            "anime-popular" => ("anime", "popular"),
            "movies-trending" => ("movie", "trending"),
            _ => ("anime", "trending")
        };

        var feed = await _gateway.GetFeedsAsync(type, category, 1, ct).ConfigureAwait(false);
        var dtos = feed.Take(20).Select(item => AnimeVirtualStore.ToBaseItemDto(_storeRegister(item))).ToArray();
        return Ok(new QueryResult<BaseItemDto>(dtos));
    }

    private AnimeVirtualEntry _storeRegister(CloudStreamMediaItem item) => _virtualStore!.RegisterMediaItem(item);
}

public class OnDemandDownloadRequest
{
    public string Provider { get; set; } = string.Empty;
    public string EpisodeId { get; set; } = string.Empty;
    public string? MediaId { get; set; }
    public string Title { get; set; } = string.Empty;
}
