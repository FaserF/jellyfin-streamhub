using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed partial class StreamRelay
{
    public async Task ServeFileAsync(HttpContext context, string id)
    {
        if (Authorized(context, id) is not { Hls: false } ticket)
        {
            context.Response.StatusCode = 403;
            return;
        }

        if (!ValidRange(context, out var range))
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var video = ticket.Video!;
        if (video.Ticket is { } song)
        {
            songs.Warm(song);
            context.Response.Headers.CacheControl = "no-store";
            if (await songs.ServeAsync(context, song, range, () => IsTicketOwnerAllowed(ticket.UserId) && ticket.Live()))
            {
                return;
            }

            if (song.Local)
            {
                MusicAudio.Forget(song.TrackId);
            }
        }

        if (!(video.Ticket is { Local: true })
            && await ProxyAsync(context, ticket, video.Url, video.Headers, range, open: !SafeHttp.Allowed(video.Url, true), timeout.Token, retryable: true, audio: video.Ticket?.ContentType))
        {
            return;
        }

        await ticket.Gate.WaitAsync(timeout.Token);
        try
        {
            if (ReferenceEquals(ticket.Video, video))
            {
                if (video.Ticket is { } expired)
                {
                    MusicAudio.Forget(expired.TrackId);
                }

                var fresh = (await ticket.Resolve(timeout.Token))[0];
                if (fresh.Hls || fresh.Ticket?.Container != video.Ticket?.Container)
                {
                    context.Response.StatusCode = 502;
                    return;
                }

                ticket.Video = fresh;
            }

            video = ticket.Video!;
        }
        finally
        {
            ticket.Gate.Release();
        }

        if (video.Ticket is { } local
            && songs.Kept(local.TrackId) == local.Container
            && await songs.ServeAsync(context, local, range, () => IsTicketOwnerAllowed(ticket.UserId) && ticket.Live()))
        {
            return;
        }

        await ProxyAsync(context, ticket, video.Url, video.Headers, range, open: !SafeHttp.Allowed(video.Url, true), timeout.Token, audio: video.Ticket?.ContentType);
    }

    public async Task ServeMasterAsync(HttpContext context, string id)
    {
        if (Authorized(context, id) is not { Hls: true } ticket)
        {
            context.Response.StatusCode = 403;
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        string text;
        ResolvedVideo video;
        try
        {
            video = await VideoAsync(ticket, timeout.Token);
            text = await http.TextAsync(video.Url, timeout.Token, headers: video.Headers, open: true);
        }
        catch (Exception ex) when (ex is SourceStatusException or ProviderException or HttpRequestException or IOException or TaskCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 502;
            }

            return;
        }

        if (!text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 502;
            }

            return;
        }

        var master = Hls.IsMaster(text)
            ? (ticket.FilmQuality ? Hls.RewriteMaster(text, video.Url, ticket.Links, FilmSources.MaxHeight, FilmSources.PreferH264) : Hls.RewriteMaster(text, video.Url, ticket.Links))
            : Hls.WrapMedia(ticket.Links.Add(video.Url, playlist: true, slot: "media"));
        await WriteAsync(context, master, "application/vnd.apple.mpegurl");
    }

    public async Task ServePartAsync(HttpContext context, string id, int index)
    {
        if (Authorized(context, id) is not { Hls: true } ticket || ticket.Links.Get(index) is not { } upstream)
        {
            context.Response.StatusCode = 403;
            return;
        }

        if (!ValidRange(context, out var range))
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var video = await VideoAsync(ticket, timeout.Token);
        if (ticket.Links.IsPlaylist(index))
        {
            var text = await http.TextAsync(upstream, timeout.Token, headers: video.Headers, open: true);
            await WriteAsync(context, Hls.RewriteMedia(text, upstream, ticket.Links, index), "application/vnd.apple.mpegurl");
            return;
        }

        if (Volatile.Read(ref ticket.SegmentFailures) >= 6
            && DateTime.UtcNow.Ticks - Interlocked.Read(ref ticket.LastFailure) < TimeSpan.FromSeconds(20).Ticks)
        {
            context.Response.StatusCode = 502;
            return;
        }

        if (ticket.Stripped.ContainsKey(index))
        {
            range = "";
        }

        try
        {
            await ProxyAsync(context, ticket, upstream, video.Headers, range, open: true, timeout.Token, segment: true, link: index);
            if (context.Response.StatusCode < 400)
            {
                Interlocked.Exchange(ref ticket.SegmentFailures, 0);
            }
            else if (context.Response.StatusCode is 403 or 429 or >= 500)
            {
                Interlocked.Increment(ref ticket.SegmentFailures);
                Interlocked.Exchange(ref ticket.LastFailure, DateTime.UtcNow.Ticks);
            }
        }
        catch (Exception ex) when (ex is SourceStatusException or ProviderException or HttpRequestException or IOException or TaskCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            Interlocked.Increment(ref ticket.SegmentFailures);
            Interlocked.Exchange(ref ticket.LastFailure, DateTime.UtcNow.Ticks);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 502;
            }
        }
    }

    public async Task ServeSubtitleAsync(HttpContext context, string id, int index, string key)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null
            || !IPAddress.IsLoopback(address)
            || !tickets.TryGetValue(id, out var ticket)
            || ticket.Expires <= DateTime.UtcNow
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(ticket.SubtitleKey))
            || !IsTicketOwnerAllowed(ticket.UserId)
            || !ticket.Live()
            || ticket.First.Subtitles is not { } subtitles
            || index < 0
            || index >= subtitles.Count)
        {
            context.Response.StatusCode = 403;
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var text = await http.TextAsync(subtitles[index].Url, timeout.Token, headers: ticket.First.Headers, open: true);
        await WriteAsync(context, Hls.WebVtt(text), "text/vtt");
    }

    private static bool ValidRange(HttpContext context, out string range)
    {
        range = context.Request.Headers.Range.ToString();
        if (range.Length == 0 || (System.Net.Http.Headers.RangeHeaderValue.TryParse(range, out var parsed) && parsed.Unit == "bytes" && parsed.Ranges.Count == 1))
        {
            return true;
        }

        context.Response.StatusCode = 416;
        return false;
    }

    private static async Task WriteAsync(HttpContext context, string body, string type)
    {
        context.Response.ContentType = type;
        context.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await context.Response.WriteAsync(body, context.RequestAborted);
        }
    }

    private async Task<bool> ProxyAsync(
        HttpContext context,
        Ticket ticket,
        Uri upstream,
        IReadOnlyDictionary<string, string> headers,
        string range,
        bool open,
        CancellationToken ct,
        bool retryable = false,
        bool segment = false,
        string? audio = null,
        int link = -1)
    {
        using var response = await SafeHttp.PatientAsync(
            () => http.OpenAsync(upstream, true, ct, range.Length == 0 ? null : range, head: HttpMethods.IsHead(context.Request.Method), headers: headers, open: open),
            ct,
            attempts: audio is null ? 1 : 3);

        if (retryable && (int)response.StatusCode is 403 or 404 or 410)
        {
            return false;
        }

        context.Response.StatusCode = (int)response.StatusCode;
        context.Response.Headers.CacheControl = "no-store";
        foreach (var name in new[] { "Content-Type", "Content-Length", "Content-Range", "Accept-Ranges" })
        {
            if (response.Content.Headers.TryGetValues(name, out var contentValues))
            {
                context.Response.Headers[name] = contentValues.ToArray();
            }
            else if (response.Headers.TryGetValues(name, out var values))
            {
                context.Response.Headers[name] = values.ToArray();
            }
        }

        if (audio is not null && response.IsSuccessStatusCode)
        {
            context.Response.ContentType = audio;
        }

        if (HttpMethods.IsHead(context.Request.Method))
        {
            return true;
        }

        await using var input = await response.Content.ReadAsStreamAsync(context.RequestAborted);
        var buffer = new byte[65536];
        var first = true;
        try
        {
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                var read = await input.ReadAsync(buffer, idle.Token);
                if (read == 0)
                {
                    break;
                }

                if (segment && first && Encoding.UTF8.GetString(buffer, 0, Math.Min(read, 64)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith('#'))
                {
                    if (!context.Response.HasStarted)
                    {
                        context.Response.StatusCode = 502;
                    }

                    break;
                }

                var skip = 0;
                if (segment
                    && first
                    && (range.Length == 0 || range.Replace(" ", "") == "bytes=0-")
                    && !context.Response.HasStarted
                    && Hls.ImagePrefix(buffer.AsSpan(0, read)) is > 0 and var image)
                {
                    skip = image;
                    if (link >= 0)
                    {
                        ticket.Stripped[link] = image;
                    }

                    var total = response.Content.Headers.ContentRange?.Length ?? response.Content.Headers.ContentLength;
                    context.Response.StatusCode = 200;
                    context.Response.Headers.Remove("Content-Range");
                    context.Response.Headers.Remove("Accept-Ranges");
                    context.Response.ContentLength = total is long length ? length - skip : null;
                    context.Response.ContentType = "video/mp2t";
                }

                first = false;
                if (!IsTicketOwnerAllowed(ticket.UserId) || !ticket.Live())
                {
                    break;
                }

                await context.Response.Body.WriteAsync(buffer.AsMemory(skip, read - skip), context.RequestAborted);
            }
        }
        catch (Exception ex) when (context.RequestAborted.IsCancellationRequested && ex is OperationCanceledException or IOException)
        {
        }

        return true;
    }
}
