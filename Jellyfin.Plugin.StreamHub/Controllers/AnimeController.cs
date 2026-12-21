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
public class AnimeController : ControllerBase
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
        var safeKey = $"{arc}_{ep}".Replace('/', '_').Replace('\\', '_').Replace(' ', '_');
        var cachePath = Path.Combine(RezeroCacheDir, $"{safeKey}.mkv");
        var partPath = $"{cachePath}.part";

        if (!System.IO.File.Exists(cachePath))
        {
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
                // Avoid stalling 45s or returning 416 on uncached MKV seeks: redirect straight to seekable HLS VOD when not a ytDub mux.
                if (string.IsNullOrWhiteSpace(ytDub))
                {
                    var hlsTarget = $"/AnimeKai/ConsumetHls/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(episodeId)}/master.m3u8?category={Uri.EscapeDataString(cat)}";
                    return Redirect(hlsTarget);
                }

                var rangeRemuxTask = MkvRemuxHelper.EnsureConsumetMkvAsync(consumetUrl, provider, episodeId, cat, _logger, CancellationToken.None, ytDub, ytDubAudioUrl, _dynamicDirectResolver);
                try
                {
                    var rangeCompleted = await Task.WhenAny(rangeRemuxTask, Task.Delay(TimeSpan.FromSeconds(15), cancellationToken)).ConfigureAwait(false);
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
                return StatusCode(StatusCodes.Status416RangeNotSatisfiable);
            }
        }

        // Stream live immediately with a single ffmpeg process (DirectStream-first via _dynamicDirectResolver),
        // and queue background caching of the current episode once live playback ends (or next episode if cached).
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "video/x-matroska";
        Response.Headers["Accept-Ranges"] = "none";
        var liveSw = System.Diagnostics.Stopwatch.StartNew();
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
