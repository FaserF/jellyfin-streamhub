using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

// A site that turns a TMDB movie or episode into a playable video.
public interface IFilmSource
{
    string Id { get; }
    string Name { get; }
    Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct);
}

// One source's answer for a title, with what its playlist says about the picture.
public sealed record FilmVersion(IFilmSource Source, IReadOnlyList<ResolvedVideo> Videos, int Height, bool? H264, TimeSpan Took)
{
    public string Label => Name(Source.Name, 0, Height, H264, Videos[0].Subtitles?.Count ?? 0, Videos[0].Quality);

    // "VidRift · 4K · H.264 · 4 subtitle tracks". The width decides when it is known, so a wide 3840x1600 film is 4K.
    public static string Name(string source, int width, int height, bool? h264, int subtitles, string fallback = "HLS")
    {
        var quality = width >= 3200 || height >= 2000 ? "4K" : width >= 1800 ? "1080p" : width >= 1200 ? "720p"
            : height > 0 ? height.ToString(CultureInfo.InvariantCulture) + "p" : fallback.Split(' ')[0];
        var codec = h264 switch { true => " · H.264", false => " · HEVC", _ => "" };
        return $"{source} · {quality}{codec}" + (subtitles == 1 ? " · 1 subtitle track" : subtitles > 1 ? $" · {subtitles} subtitle tracks" : "");
    }
}

// Movies & TV sources. Every enabled site is asked at once; answers are deduplicated and ranked via UnifiedStreamDeduplicator.
public sealed class FilmSources(IEnumerable<IFilmSource> sources, VideoHealth health, SafeHttp http)
{
    public static readonly string[] Order = StreamingProviderCatalog.OrderFor(StreamingProviderKind.Film);

    public static bool IsEnabled(string id) => StreamingRuntime.Config.IsProviderEnabled(id);

    public static int? MaxHeight => StreamingRuntime.Config.FilmMaxHeight is > 0 and var cap ? cap : null;
    public static bool PreferH264 => StreamingRuntime.Config.FilmPreferH264 != false;

    public IReadOnlyList<IFilmSource> Enabled => sources
        .Where(s => IsEnabled(s.Id))
        .OrderBy(s => health.Usable(s.Id) ? 0 : 1)
        .ThenBy(s => Array.IndexOf(Order, s.Id) is var i and >= 0 ? i : Order.Length)
        .ToArray();

    public static IReadOnlyList<FilmVersion> Rank(IEnumerable<FilmVersion> versions, int? maxHeight, bool preferH264) =>
        UnifiedStreamDeduplicator.DeduplicateAndRank(versions, maxHeight, preferH264, deduplicate: false);

    public async Task<(int Height, bool? H264)> DescribeAsync(ResolvedVideo video, CancellationToken ct)
    {
        var labelled = LabelHeight(video.Quality);
        bool? named = video.Quality.Contains("HEVC", StringComparison.OrdinalIgnoreCase) ? false
            : video.Quality.Contains("H.264", StringComparison.OrdinalIgnoreCase) ? true : null;
        if (!video.Hls) return (labelled, named);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            var text = await http.TextAsync(video.Url, limit.Token, headers: video.Headers, open: true).ConfigureAwait(false);
            if (Hls.IsMaster(text) && Hls.Best(text, MaxHeight, PreferH264) is { } best)
                return (best.Height > 0 ? best.Height : labelled, best.Codecs is null ? named : best.H264);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
        return (labelled, named);
    }

    public static int LabelHeight(string? quality) => quality is not null
        && Regex.Match(quality, @"(\d{3,4})p", RegexOptions.None, TimeSpan.FromSeconds(1)) is { Success: true } m
        && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var h) ? h
        : quality?.Contains("4K", StringComparison.OrdinalIgnoreCase) == true ? 2160 : 0;

    public async Task<IReadOnlyList<FilmVersion>> ResolveAllAsync(
        Film film,
        int? season,
        int? episode,
        CancellationToken ct,
        TimeSpan? grace = null,
        IReadOnlySet<string>? allowedProviderIds = null)
    {
        var selected = allowedProviderIds is not null
            ? sources.Where(s => allowedProviderIds.Contains(s.Id))
                .OrderBy(s => health.Usable(s.Id) ? 0 : 1)
                .ThenBy(s => Array.IndexOf(Order, s.Id) is var i and >= 0 ? i : Order.Length)
                .ToArray()
            : Enabled;

        if (selected.Count == 0)
        {
            throw new ProviderException("Every Movies & TV source is switched off in the settings.");
        }

        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        all.CancelAfter(TimeSpan.FromSeconds(40));
        var errors = new ConcurrentDictionary<string, string>();
        var tasks = selected.Select(source => AskAsync(source, film, season, episode, errors, all.Token)).ToList();
        var found = new List<FilmVersion>();
        var pending = new List<Task>(tasks);
        using var after = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
        var waited = Task.Delay(Timeout.Infinite, after.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        try
        {
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending.Append(waited)).ConfigureAwait(false);
                if (done == waited) break;
                pending.Remove(done);
                if (await (Task<FilmVersion?>)done is { } version)
                {
                    if (found.Count == 0) after.CancelAfter(grace ?? TimeSpan.FromSeconds(2));
                    found.Add(version);
                }
            }
        }
        finally
        {
            after.Cancel();
            all.Cancel();
        }

        ct.ThrowIfCancellationRequested();
        if (found.Count > 0) return UnifiedStreamDeduplicator.DeduplicateAndRank(found, MaxHeight, PreferH264, StreamingRuntime.Config.DeduplicateStreamsAcrossProviders);

        var order = selected.Select(s => s.Name).ToList();
        var reasons = errors.OrderBy(e => order.IndexOf(e.Key)).Select(e => e.Key + ": " + e.Value).ToList();
        throw new ProviderException("No source could play this title right now (" + (reasons.Count > 0 ? string.Join("; ", reasons) : "no source answered in time") + "). Please try again later.");
    }

    private async Task<FilmVersion?> AskAsync(
        IFilmSource source,
        Film film,
        int? season,
        int? episode,
        ConcurrentDictionary<string, string> errors,
        CancellationToken ct)
    {
        await Task.Yield();
        var clock = Stopwatch.StartNew();
        try
        {
            var videos = UnifiedStreamDeduplicator.DeduplicateVideos(await source.ResolveAsync(film, season, episode, ct).ConfigureAwait(false));
            if (videos.Count == 0) { errors[source.Name] = "no video"; return null; }
            var (height, h264) = await DescribeAsync(videos[0], ct).ConfigureAwait(false);
            return new FilmVersion(source, videos, height, h264, clock.Elapsed);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or IOException or JsonException or UriFormatException
            or RegexMatchTimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            health.Failed(source.Id, ex, ct);
            errors[source.Name] = ex is SourceStatusException { Status: 404 } ? "not listed"
                : ex is SourceStatusException status ? $"HTTP {status.Status}" : ex is ProviderException ? ex.Message.TrimEnd('.') : "unavailable";
            return null;
        }
        catch (OperationCanceledException) { errors.TryAdd(source.Name, "too slow"); return null; }
    }

    public IFilmSource? Get(string id) => sources.FirstOrDefault(s => s.Id == id);
}
