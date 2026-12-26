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

/// <summary>
/// REST API controller for Anime Kai &amp; Fan-Edits plugin management.
/// Supports both /AnimeKai/* and /Rezero/* routes for 100% backward compatibility.
/// </summary>
[ApiController]
[Route("StreamHub")]
[Route("AnimeKai")]
[Route("Rezero")]
public partial class AnimeController : ControllerBase
{
    private static readonly System.Net.Http.HttpClient SharedProxyHttpClient = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime ExpiresUtc, string Body)> _masterPlaylistCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime ExpiresUtc, string Body)> _directPlaylistCache = new(StringComparer.Ordinal);
    private readonly IAnimeSyncService _syncService;
    private readonly IEnumerable<IAnimeStreamProvider> _providers;
    private readonly IRezeroApiClient _rezeroApiClient;
    private readonly SeerrBridgeService _seerrBridge;
    private readonly StreamRequestService _requestService;
    private readonly ConsumetDynamicDirectResolver _dynamicDirectResolver;
    private readonly MediaBrowser.Controller.Library.ILibraryManager _libraryManager;
    private readonly ILogger<AnimeController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeController"/> class.
    /// </summary>
    public AnimeController(
        IAnimeSyncService syncService,
        IEnumerable<IAnimeStreamProvider> providers,
        IRezeroApiClient rezeroApiClient,
        SeerrBridgeService seerrBridge,
        StreamRequestService requestService,
        ConsumetDynamicDirectResolver dynamicDirectResolver,
        MediaBrowser.Controller.Library.ILibraryManager libraryManager,
        ILogger<AnimeController> logger)
    {
        _syncService = syncService;
        _providers = providers;
        _rezeroApiClient = rezeroApiClient;
        _seerrBridge = seerrBridge;
        _requestService = requestService;
        _dynamicDirectResolver = dynamicDirectResolver;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>
    /// Retrieves current synchronization status, active providers, and storage detection info.
    /// </summary>
    [HttpGet("Status")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetStatus()
    {
        var storageRoot = _syncService.ResolveDedicatedStorageRoot();
        var targetLibraryRoot = AnimeStorageLinker.ResolveTargetTvLibraryRoot(Config, _libraryManager) ?? storageRoot;
        var isSymlinkActive = false;
        try
        {
            var probeTargets = new[]
            {
                Path.Combine(targetLibraryRoot, "One Pace", "Season 01"),
                Path.Combine(targetLibraryRoot, "Naruto Kai", "Season 01"),
                Path.Combine(targetLibraryRoot, "Bleach Kai", "Season 01"),
                Path.Combine(storageRoot, "ReZero", Config.SeasonFolder)
            };

            if (Directory.Exists(targetLibraryRoot))
            {
                foreach (var rzDir in Directory.GetDirectories(targetLibraryRoot, "*Re*ZERO*", SearchOption.TopDirectoryOnly))
                {
                    var rzSeason = Path.Combine(rzDir, Config.SeasonFolder);
                    if (Directory.Exists(rzSeason) && !string.IsNullOrEmpty(new DirectoryInfo(rzSeason).LinkTarget))
                    {
                        isSymlinkActive = true;
                        break;
                    }
                }
            }

            if (!isSymlinkActive)
            {
                isSymlinkActive = probeTargets.Any(p => Directory.Exists(p) && !string.IsNullOrEmpty(new DirectoryInfo(p).LinkTarget));
            }
        }
        catch
        {
            isSymlinkActive = false;
        }

        var providerStatuses = _providers.Select(p => new
        {
            p.ProviderId,
            p.DisplayName,
            Enabled = p.IsEnabled(Config)
        }).ToList();

        return Ok(new
        {
            StorageRoot = storageRoot,
            DedicatedStoragePath = Config.DedicatedStoragePath,
            AutoRegisterLibraryPath = Config.AutoRegisterLibraryPath,
            DefaultTargetLibraryPath = Config.DefaultTargetLibraryPath,
            ResolvedTargetLibraryPath = targetLibraryRoot,
            EnableSymlink = Config.EnableSymlink,
            IsSymlinkActive = isSymlinkActive,
            EnableAutoSync = Config.EnableAutoSync,
            SyncIntervalHours = Config.SyncIntervalHours,
            LastSyncUtc = Config.LastSyncUtc,
            LastSyncStatus = Config.LastSyncStatus,
            TotalSyncedEpisodes = Config.TotalSyncedEpisodes,
            CleanOppositeModeFiles = Config.CleanOppositeModeFiles,
            OfferAllQualitiesInPlayer = Config.OfferAllQualitiesInPlayer,
            Providers = providerStatuses,

            // Re:Zero fields for backwards compatibility
            EnableRezero = Config.EnableRezero,
            IntegrationMode = Config.IntegrationMode,
            MatchingStrategy = Config.MatchingStrategy,
            TargetSeriesPath = Config.TargetSeriesPath,
            SeasonFolder = Config.SeasonFolder,
            SeasonNumber = Config.SeasonNumber,
            SyncMode = Config.SyncMode,
            PreferredLanguage = Config.PreferredLanguage,
            PreferredCaptions = Config.PreferredCaptions,
            StreamFormat = Config.StreamFormat,

            // One Pace
            EnableOnePace = Config.EnableOnePace,
            OnePaceIntegrationMode = Config.OnePaceIntegrationMode,
            OnePaceLanguage = Config.OnePaceLanguage,
            OnePacePreferredQuality = Config.OnePacePreferredQuality,

            // Naruto Kai & Bleach Kai
            EnableNarutoKai = Config.EnableNarutoKai,
            EnableBleachKai = Config.EnableBleachKai,

            // Consumet
            EnableConsumet = Config.EnableConsumet,
            ConsumetApiUrl = Config.ConsumetApiUrl,
            ConsumetProvider = Config.ConsumetProvider,
            ConsumetSubscribedShows = Config.ConsumetSubscribedShows
        });
    }

    /// <summary>
    /// Fetches all registered providers and their active states.
    /// </summary>
    [HttpGet("Providers")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetProviders()
    {
        return Ok(_providers.Select(p => new
        {
            p.ProviderId,
            p.DisplayName,
            Enabled = p.IsEnabled(Config)
        }));
    }

    /// <summary>
    /// Discovers or searches anime via Seerr (anime-filtered) or Jikan fallback.
    /// </summary>
    [HttpGet("Discover")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AnimeDiscoverItem>>> DiscoverAnime(
        [FromQuery] string? query = null,
        CancellationToken cancellationToken = default)
    {
        var items = await _seerrBridge.DiscoverAnimeAsync(query, Config, cancellationToken).ConfigureAwait(false);
        return Ok(items);
    }

    /// <summary>
    /// Lists recent anime requests submitted through the portal.
    /// </summary>
    [HttpGet("Requests")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<StreamRequestRecord>> GetRequests()
    {
        return Ok(_requestService.GetRequests());
    }

    /// <summary>
    /// Submits an anime request, auto-fulfills via enabled providers/Consumet, and notifies via Seerr.
    /// </summary>
    [HttpPost("Request")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<StreamRequestRecord>> SubmitRequest(
        [FromBody] StreamRequestDto body,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(body?.Title))
        {
            return BadRequest(new { error = "Title is required." });
        }

        var username = User?.Identity?.Name ?? "Jellyfin User";
        var record = await _requestService.SubmitRequestAsync(body.Title, body.Slug, body.TmdbId, username, body.Provider, body.MediaType, cancellationToken).ConfigureAwait(false);
        return Ok(record);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> RezeroRemuxLocks = new();
    private const string RezeroCacheDir = "/tmp/animekai-rezero-cache";
    private const int MaxCachedRezeroFiles = 2;

    /// <summary>
    /// Remuxes Re:Zero v2 HLS tracks into a seekable Matroska (.mkv) file on disk (cached, LRU-pruned)
    /// and serves it with full HTTP Range support so clients get exact duration, instant seeking,
    /// and reliable JP/EN audio and subtitle switching identical to local MKV files.
    /// </summary>
    [HttpGet("Stream/rezero/{arc}/{ep}.mkv")]
    [HttpHead("Stream/rezero/{arc}/{ep}.mkv")]
    [AllowAnonymous]
    public async Task<IActionResult> StreamRezeroMkv(string arc, string ep, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(arc) || string.IsNullOrWhiteSpace(ep) ||
            arc.Contains("..", StringComparison.Ordinal) || ep.Contains("..", StringComparison.Ordinal))
        {
            return BadRequest();
        }

        Directory.CreateDirectory(RezeroCacheDir);
        var fullCacheDir = Path.GetFullPath(RezeroCacheDir);
        var safeKey = SanitizeCacheToken($"{arc}_{ep}");
        var cachePath = Path.GetFullPath(Path.Combine(fullCacheDir, $"{safeKey}.mkv"));
        var dirPrefix = fullCacheDir.EndsWith(Path.DirectorySeparatorChar) ? fullCacheDir : fullCacheDir + Path.DirectorySeparatorChar;
        if (!cachePath.StartsWith(dirPrefix, StringComparison.Ordinal))
        {
            return BadRequest();
        }

        var partPath = $"{cachePath}.part";

        if (!System.IO.File.Exists(cachePath))
        {
            PruneRezeroLocks(safeKey);
            var gate = RezeroRemuxLocks.GetOrAdd(safeKey, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!System.IO.File.Exists(cachePath))
                {
                    PruneRezeroCache();
                    var baseUrl = $"https://media.rezeroperfect.run/HLS/{Uri.EscapeDataString(arc)}/{Uri.EscapeDataString(ep)}/v2";
                    var ffmpegPath = System.IO.File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg") ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : "ffmpeg";

                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("-v");
                    psi.ArgumentList.Add("error");
                    psi.ArgumentList.Add("-y");
                    psi.ArgumentList.Add("-fflags");
                    psi.ArgumentList.Add("+genpts");
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add($"{baseUrl}/video/1080p/index.m3u8");
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add($"{baseUrl}/audio/jp/index.m3u8");
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add($"{baseUrl}/audio/en/index.m3u8");
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add($"{baseUrl}/subs/jp/jp.vtt?v=v2");
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add($"{baseUrl}/subs/en/en.vtt?v=v2");
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("0:v:0");
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("1:a:0");
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("2:a:0");
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("3:s:0?");
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("4:s:0?");
                    psi.ArgumentList.Add("-c:v");
                    psi.ArgumentList.Add("copy");
                    psi.ArgumentList.Add("-c:a");
                    psi.ArgumentList.Add("copy");
                    psi.ArgumentList.Add("-c:s");
                    psi.ArgumentList.Add("srt");
                    psi.ArgumentList.Add("-metadata:s:a:0");
                    psi.ArgumentList.Add("language=jpn");
                    psi.ArgumentList.Add("-metadata:s:a:0");
                    psi.ArgumentList.Add("title=Japanese");
                    psi.ArgumentList.Add("-disposition:a:0");
                    psi.ArgumentList.Add("default");
                    psi.ArgumentList.Add("-metadata:s:a:1");
                    psi.ArgumentList.Add("language=eng");
                    psi.ArgumentList.Add("-metadata:s:a:1");
                    psi.ArgumentList.Add("title=English");
                    psi.ArgumentList.Add("-disposition:a:1");
                    psi.ArgumentList.Add("0");
                    psi.ArgumentList.Add("-metadata:s:s:0");
                    psi.ArgumentList.Add("language=eng");
                    psi.ArgumentList.Add("-metadata:s:s:0");
                    psi.ArgumentList.Add("title=English (Japanese Audio)");
                    psi.ArgumentList.Add("-disposition:s:0");
                    psi.ArgumentList.Add("default");
                    psi.ArgumentList.Add("-metadata:s:s:1");
                    psi.ArgumentList.Add("language=eng");
                    psi.ArgumentList.Add("-metadata:s:s:1");
                    psi.ArgumentList.Add("title=English Dub");
                    psi.ArgumentList.Add("-disposition:s:1");
                    psi.ArgumentList.Add("0");
                    psi.ArgumentList.Add("-f");
                    psi.ArgumentList.Add("matroska");
                    psi.ArgumentList.Add(partPath);

                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc == null)
                    {
                        return StatusCode(StatusCodes.Status500InternalServerError);
                    }

                    var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
                    await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    var stderr = await stderrTask.ConfigureAwait(false);

                    if (proc.ExitCode != 0 || !System.IO.File.Exists(partPath))
                    {
                        _logger.LogWarning("Re:Zero MKV remux failed ({ExitCode}) for {Arc}/{Ep}: {Error}", proc.ExitCode, arc, ep, stderr);
                        if (System.IO.File.Exists(partPath))
                        {
                            System.IO.File.Delete(partPath);
                        }

                        return StatusCode(StatusCodes.Status502BadGateway);
                    }

                    System.IO.File.Move(partPath, cachePath, overwrite: true);
                }
            }
            finally
            {
                gate.Release();
                PruneRezeroLocks(safeKey);
            }
        }

        try
        {
            System.IO.File.SetLastAccessTimeUtc(cachePath, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not update cache access time for {Path}", cachePath);
        }

        Response.Headers["Access-Control-Allow-Origin"] = "*";
        return PhysicalFile(cachePath, "video/x-matroska", enableRangeProcessing: true);
    }

    private static void PruneRezeroCache()
    {
        if (!Directory.Exists(RezeroCacheDir))
        {
            return;
        }

        var files = new DirectoryInfo(RezeroCacheDir)
            .GetFiles("*.mkv")
            .OrderByDescending(f => f.LastAccessTimeUtc)
            .ToList();

        foreach (var stalePart in new DirectoryInfo(RezeroCacheDir).GetFiles("*.part"))
        {
            if (stalePart.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-15))
            {
                try
                {
                    stalePart.Delete();
                }
                catch (IOException)
                {
                    // File currently being written
                }
            }
        }

        for (var i = MaxCachedRezeroFiles - 1; i < files.Count; i++)
        {
            try
            {
                files[i].Delete();
            }
            catch (IOException)
            {
                // File currently being streamed
            }
        }
    }
}
