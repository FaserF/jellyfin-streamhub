using System.Collections.Concurrent;
using System.Diagnostics;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public static class TestLimit
{
    private static readonly ConcurrentDictionary<string, DateTime> Last = new();

    public static bool TryStart(string source)
    {
        var last = Last.GetOrAdd(source, DateTime.MinValue);
        return DateTime.UtcNow - last >= TimeSpan.FromSeconds(10) && Last.TryUpdate(source, DateTime.MaxValue, last);
    }

    public static void End(string source) => Last[source] = DateTime.UtcNow;
}

public sealed class VideoHealth(ILogger<VideoHealth>? logger = null)
{
    public static readonly string[] Sources = StreamingProviderCatalog.All.Select(d => d.Id).ToArray();
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, CatalogBreaker> breakers = new();
    private readonly ConcurrentDictionary<string, double> speeds = new();

    public CatalogBreaker Breaker(string source) => breakers.GetOrAdd(
        source,
        id => new CatalogBreaker(limit: 3, window: TimeSpan.FromMinutes(10), slow: Slow, probed: true)
        {
            Name = Label(id),
            Logger = logger
        });

    public static string Label(string source) => StreamingProviderCatalog.Label(source);

    public bool Usable(string source) => Breaker(source).Usable(DateTime.UtcNow);

    public void Started(string source, TimeSpan took)
    {
        speeds.AddOrUpdate(source, took.TotalSeconds, (_, old) => old * 0.7 + took.TotalSeconds * 0.3);
        var breaker = Breaker(source);
        if (breaker.Usable(DateTime.UtcNow))
        {
            breaker.Success(DateTime.UtcNow);
        }
        else
        {
            breaker.Checked(DateTime.UtcNow, null);
        }
    }

    public void Checked(string source, VideoCheck check, bool manual)
    {
        var breaker = Breaker(source);
        if (!check.Outage)
        {
            breaker.Checked(DateTime.UtcNow, null);
        }
        else if (manual && breaker.Usable(DateTime.UtcNow))
        {
            breaker.Failure(DateTime.UtcNow, check.Problem ?? "no answer");
        }
        else
        {
            breaker.Checked(DateTime.UtcNow, check.Problem);
        }
    }

    public string Key => string.Concat(Sources.Select(source => Usable(source) ? "1" : "0"));

    public void Failed(string source, Exception ex, CancellationToken caller)
    {
        if (CatalogBreaker.IsOutage(ex, caller))
        {
            Breaker(source).Failure(DateTime.UtcNow, CatalogBreaker.Cause(ex));
        }
    }

    public void FailedAtOnce(string source, Exception ex, CancellationToken caller)
    {
        if (CatalogBreaker.IsOutage(ex, caller))
        {
            Breaker(source).Checked(DateTime.UtcNow, CatalogBreaker.Cause(ex));
        }
    }

    public double? Typical(string source) => speeds.TryGetValue(source, out var seconds) ? seconds : null;

    public IEnumerable<T> Fastest<T>(IEnumerable<T> items, Func<T, string> source) => items
        .Select((item, index) => (item, index))
        .OrderBy(p => Usable(source(p.item)) ? 0 : 1)
        .ThenBy(p => Typical(source(p.item)) ?? double.MaxValue)
        .ThenBy(p => p.index)
        .Select(p => p.item);

    public string? Describe(string source)
    {
        var status = Breaker(source).Status(DateTime.UtcNow);
        if (status.State != SourceHealth.Healthy)
        {
            return $"{Label(source)} is not answering right now ({status.LastError}); StreamHub checks it again in the background and plays from another site meanwhile.";
        }

        return Typical(source) is { } seconds ? $"Usually starts in about {Math.Max(1, Math.Round(seconds)):0} s." : null;
    }
}

public sealed record VideoCheck(string? Problem, bool Outage)
{
    public static readonly VideoCheck Works = new(null, false);
}

public sealed class VideoChecks(IEnumerable<IAnimeSource> anime, TmdbCatalog tmdb, FlixSource flix, IEnumerable<IFilmSource> films, LiveTvPlaylistService? liveTv = null, SafeHttp? http = null)
{
    private static readonly Anime Frieren = new(154587, "Sousou no Frieren", ["Frieren: Beyond Journey's End", "Frieren"], 2023, "", null, 24, false, [], MalId: 52991, AvailableEpisodes: 28);
    private static readonly Film Inception = new(27205, FilmKind.Movie, "Inception", 2010, "", null, 148, false);

    public async Task<VideoCheck> CheckAsync(string source, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            switch (source)
            {
                case "tmdb":
                    if (!TmdbCatalog.HasKey)
                    {
                        return new("no TMDB API key is set", false);
                    }

                    await tmdb.ProbeAsync(limit.Token);
                    return VideoCheck.Works;

                case "flix":
                    flix.Forget(Inception);
                    return (await flix.ResolveAsync(Inception, null, null, limit.Token)).Count > 0 ? VideoCheck.Works : new("no video was found", false);

                case var film when films.FirstOrDefault(f => f.Id == film) is { } fallback:
                    return (await fallback.ResolveAsync(Inception, null, null, limit.Token)).Count > 0 ? VideoCheck.Works : new("no video was found", false);

                case var live when StreamingProviderCatalog.Get(live)?.Kind == StreamingProviderKind.LiveTv:
                    if (liveTv is null)
                    {
                        return new("live tv service unavailable", false);
                    }

                    return await liveTv.ProbeSourceAsync(live, StreamingRuntime.Config, limit.Token);

                default:
                    if (anime.FirstOrDefault(a => a.Id == source) is not { } site)
                    {
                        return new("unknown source", false);
                    }

                    var match = await SourceRegistry.MatchAsync(site, Frieren, limit.Token);
                    if (match.Titles.Count == 0)
                    {
                        return new("search: " + (match.Error ?? "a well-known title was not found"), match.Error is not null);
                    }

                    var episodes = await site.EpisodesAsync(match.Titles[0].Id, Frieren, limit.Token);
                    if (episodes.Count == 0)
                    {
                        return new("the episode list is empty", false);
                    }

                    var videos = await site.ResolveAsync(episodes[0].Id, limit.Token);
                    if (videos.Count == 0)
                    {
                        return new("no video was found", false);
                    }

                    return http is null
                        ? VideoCheck.Works
                        : await ProbeVideoPlayableAsync(http, videos[0], limit.Token);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new(ex is ProviderException ? ex.Message : CatalogBreaker.Cause(ex), CatalogBreaker.IsOutage(ex, ct));
        }
    }

    internal static async Task<VideoCheck> ProbeVideoPlayableAsync(SafeHttp http, ResolvedVideo video, CancellationToken ct)
    {
        try
        {
            var probeTarget = video.Url;
            var isHls = video.Hls || video.Url.AbsolutePath.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
            if (isHls)
            {
                var playlistText = await http.TextAsync(video.Url, ct, headers: video.Headers, open: true, limit: TimeSpan.FromSeconds(10));
                if (!playlistText.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                {
                    return new("playlist was not valid HLS", true);
                }

                var firstUri = Hls.FirstMediaUri(playlistText, video.Url);
                if (firstUri is null)
                {
                    return new("playlist had no media entries", true);
                }

                if (Hls.IsMaster(playlistText))
                {
                    var mediaText = await http.TextAsync(firstUri, ct, headers: video.Headers, open: true, limit: TimeSpan.FromSeconds(10));
                    if (!mediaText.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                    {
                        return new("variant playlist was not valid HLS", true);
                    }

                    var segUri = Hls.FirstMediaUri(mediaText, firstUri);
                    if (segUri is null)
                    {
                        return new("variant playlist had no segments", true);
                    }

                    probeTarget = segUri;
                }
                else
                {
                    probeTarget = firstUri;
                }
            }

            using var resp = await http.OpenAsync(probeTarget, true, ct, range: "bytes=0-1023", head: false, headers: video.Headers, open: true);
            var code = (int)resp.StatusCode;
            if (code is 403 or 429 or >= 500)
            {
                return new($"segment HTTP {code}", true);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new($"segment HTTP {code}", false);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            var buf = new byte[64];
            var read = await stream.ReadAsync(buf, ct);
            if (read == 0)
            {
                return new("segment returned empty body", true);
            }

            var headText = System.Text.Encoding.UTF8.GetString(buf, 0, read).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (headText.StartsWith('<') || (isHls && headText.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)))
            {
                return new("segment returned non-video payload", true);
            }

            return VideoCheck.Works;
        }
        catch (SourceStatusException ex) when (ex.Status is 403 or 429 or >= 500)
        {
            return new($"playlist HTTP {ex.Status}", true);
        }
    }
}

public sealed class VideoProbe(VideoHealth health, VideoChecks checks, ILogger<VideoProbe> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stop);
                var config = StreamingRuntime.Config;
                if (!config.EnableStreamingChannels)
                {
                    continue;
                }

                foreach (var source in VideoHealth.Sources)
                {
                    var status = health.Breaker(source).Status(DateTime.UtcNow);
                    if (status.State == SourceHealth.Healthy || status.NextCheck > DateTime.UtcNow)
                    {
                        continue;
                    }

                    if (FilmSources.Order.Contains(source) ? !FilmChannel.IsAvailable || !FilmSources.IsEnabled(source) : !SourceRegistry.IsEnabled(source, config))
                    {
                        continue;
                    }

                    VideoCheck check;
                    try
                    {
                        check = await checks.CheckAsync(source, stop);
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        check = new(ex.GetType().Name, true);
                    }

                    health.Checked(source, check, manual: false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning("StreamHub video source check failed ({ErrorType})", ex.GetType().Name);
            }
        }
    }
}

public sealed record VideoSourceLine(
    string Id,
    string Name,
    string Kind,
    string Description,
    bool RequiresVpn,
    bool SupportsSeerrScan,
    bool Enabled,
    bool SeerrEnabled,
    HealthLine Health,
    double? TypicalSeconds);

[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("StreamHub/VideoSources")]
public sealed class VideoSourcesController(VideoHealth health, VideoChecks checks) : ControllerBase
{
    public static readonly string[] Sources = [.. VideoHealth.Sources, "tmdb"];

    [HttpGet]
    public ActionResult<Dictionary<string, VideoSourceLine>> Get()
    {
        var cfg = StreamingRuntime.Config;
        return Ok(StreamingProviderCatalog.All.ToDictionary(
            d => d.Id,
            d => new VideoSourceLine(
                d.Id,
                d.DisplayName,
                d.Kind.ToString(),
                d.Description,
                d.RequiresVpn,
                d.SupportsSeerrScan,
                cfg.IsProviderEnabled(d.Id),
                cfg.IsSeerrProviderEnabled(d.Id),
                HealthLine.From(health.Breaker(d.Id).Status(DateTime.UtcNow)),
                health.Typical(d.Id))));
    }

    [HttpPost("Test")]
    public async Task<ActionResult<SourceTest>> Test([FromQuery] string source, CancellationToken ct)
    {
        if (!Sources.Contains(source))
        {
            return BadRequest();
        }

        if (!TestLimit.TryStart("video/" + source))
        {
            return StatusCode(429);
        }

        var clock = Stopwatch.StartNew();
        try
        {
            VideoCheck check;
            try
            {
                check = await checks.CheckAsync(source, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                check = new(ex.GetType().Name, true);
            }

            if (source != "tmdb")
            {
                health.Checked(source, check, manual: true);
            }

            return Ok(new SourceTest(true, check.Problem, clock.Elapsed.TotalSeconds));
        }
        finally
        {
            TestLimit.End("video/" + source);
        }
    }
}
