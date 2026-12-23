using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MediaBrowser.Common.Api;

using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed partial class MusicSaver
{
    private static readonly Dictionary<string, byte[]> Images = new()
    {
        [".jpg"] = [0xff, 0xd8], [".png"] = [0x89, 0x50, 0x4e, 0x47], [".webp"] = "RIFF"u8.ToArray()
    };

    // The cover a saved album keeps beside its songs, so apps show it without asking the catalog. Only a folder whose
    // marker names this very release counts: another edition's cover may differ.
    public static string? SavedCover(MusicRelease release)
    {
        if (Folder is not { } root) return null;
        foreach (var folder in new[] { MusicPaths.Album(root, release), MusicPaths.Album(root, release, edition: true) })
            try
            {
                var marker = Path.Combine(folder, Marker);
                if (!File.Exists(marker) || new FileInfo(marker).Length > 64 || File.ReadAllText(marker).Trim() != release.Id) continue;
                foreach (var extension in Images.Keys)
                    if (Path.Combine(folder, "cover" + extension) is var path && File.Exists(path)) return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private async Task CoverAsync(MusicRelease release, string folder, CancellationToken ct)
    {
        if (release.Artwork is not { } artwork || Path.GetExtension(new Uri(artwork).AbsolutePath) is not { } extension
            || !Images.TryGetValue(extension, out var magic)) return;
        var path = Path.Combine(folder, "cover" + extension);
        if (File.Exists(path)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        var part = MusicPaths.Temporary(path);
        try
        {
            using var response = await http.OpenAsync(new Uri(artwork), false, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > 20 * 1024 * 1024) return;
            if (await WriteAsync(response, part, 20 * 1024 * 1024, magic, timeout.Token) && !File.Exists(path)) File.Move(part, path, overwrite: false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ProviderException or OperationCanceledException && !ct.IsCancellationRequested) { }
        finally { Discard(part); }
    }

    private async Task SongAsync(MusicTrack track, string path, IReadOnlyList<(string Key, string Value)> tags, CancellationToken ct)
    {
        // Deezer has no audio: a song found there is saved from the catalog's copy of the same recording.
        var upstream = MusicCatalog.StreamUri(await catalog.TwinAsync(track, ct) ?? throw new ProviderException("The music catalog has no lossless copy of " + track.Title + "."));
        var part = MusicPaths.Temporary(path);
        try
        {
            await FetchAsync(track.Id, upstream, part, ct);
            await RetagAsync(part, tags, ct);
            // Never replace a file that is already there, whoever put it there.
            if (!File.Exists(path)) File.Move(part, path, overwrite: false);
        }
        finally { Discard(part); }
    }

    private async Task FetchAsync(string trackId, Uri upstream, string part, CancellationToken ct)
    {
        await using (var cached = songs.OpenComplete(trackId, "flac"))
            if (cached is not null)
            {
                await using var file = NewFile(part);
                await cached.CopyToAsync(file, ct);
                return;
            }
        // The catalog often drops a long download partway; each attempt carries on from the byte it reached, and
        // only attempts that get nowhere count against the limit.
        long size = 0;
        for (int busy = 0, broken = 0; ; )
        {
            var wait = lastFetch + Pace - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            lastFetch = DateTime.UtcNow;
            var from = size > 0 && File.Exists(part) ? new FileInfo(part).Length : 0;
            // A connection that stalls must not hold every user's queue until Jellyfin restarts.
            using var song = CancellationTokenSource.CreateLinkedTokenSource(ct);
            song.CancelAfter(TimeSpan.FromMinutes(20));
            try
            {
                using var response = await http.OpenAsync(upstream, true, song.Token, from > 0 ? $"bytes={from}-" : null);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    if (++busy >= BusyLimit) throw new ProviderException("The music catalog kept refusing downloads. Star the album again later to retry.");
                    logger.LogInformation("StreamHub music library: the catalog is busy, waiting {Minutes} minutes", Busy.TotalMinutes);
                    await Task.Delay(Busy, ct);
                    continue;
                }
                if ((int)response.StatusCode >= 500) throw new HttpRequestException("The catalog answered " + (int)response.StatusCode);
                if (from == 0)
                {
                    if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not long length || length is <= 0 or > MusicCache.SongLimit)
                        throw new ProviderException($"The catalog answered HTTP {(int)response.StatusCode} for a song of this album.");
                    size = length;
                }
                else if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { } range
                    || range.From != from || range.Length != size)
                {
                    // The catalog did not continue where the file stopped; start the song again.
                    size = 0;
                    throw new IOException("The catalog did not resume the song.");
                }
                await AppendAsync(response, part, from, size, song.Token);
                if (new FileInfo(part).Length == size && await StartsWithAsync(part, "fLaC"u8.ToArray(), ct)) return;
                size = 0;
                throw new IOException("A song arrived damaged.");
            }
            // Dropped and stalled downloads, and catalog hiccups, are tried again a little later.
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                var progressed = size > 0 && File.Exists(part) && new FileInfo(part).Length > from;
                if (progressed) broken = 0;
                else if (++broken >= 3) throw;
                logger.LogInformation("StreamHub music library: a download broke off ({ErrorType}), {Action}", ex.GetType().Name, progressed ? "resuming" : "trying again");
                await Task.Delay(progressed ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(1), ct);
            }
        }
    }

    private static async Task AppendAsync(HttpResponseMessage response, string part, long from, long size, CancellationToken ct)
    {
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        if (from > 0 && new FileInfo(part).LinkTarget is not null) throw new IOException("The partial song was replaced by a link.");
        await using var file = from > 0 ? new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true) : NewFile(part);
        var buffer = new byte[1 << 16];
        for (var written = from; ; )
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            var read = await input.ReadAsync(buffer, idle.Token);
            if (read == 0) return;
            if ((written += read) > size) throw new IOException("The catalog sent more than the song's size.");
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private static async Task<bool> StartsWithAsync(string path, byte[] magic, CancellationToken ct)
    {
        var head = new byte[magic.Length];
        await using var check = new FileStream(path, FileMode.Open, FileAccess.Read);
        return await check.ReadAsync(head, ct) == head.Length && head.AsSpan().SequenceEqual(magic);
    }

    // The metadata is at the start and small; the new header is written, then the audio copied after it unchanged.
    private static async Task RetagAsync(string part, IReadOnlyList<(string Key, string Value)> tags, CancellationToken ct)
    {
        await using (var file = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
        {
            var head = new byte[(int)Math.Min(file.Length, 16 * 1024 * 1024)];
            await file.ReadExactlyAsync(head, ct);
            var audio = MusicGain.AudioStart(head) ?? throw new ProviderException("A song of this album is not a FLAC file.");
            var header = MusicTags.Retag(head, tags) ?? throw new ProviderException("A song of this album has metadata StreamHub cannot rewrite.");
            var tagged = part + ".tag";
            try
            {
                await using (var output = NewFile(tagged))
                {
                    await output.WriteAsync(header, ct);
                    file.Position = audio;
                    await file.CopyToAsync(output, ct);
                }
                File.Move(tagged, part, overwrite: true);
            }
            finally { Discard(tagged); }
        }
    }

    // Moved into place only when whole, so the library never scans half a file.
    // The cover: written whole or not at all, and only when it is the image it claims to be.
    private static async Task<bool> WriteAsync(HttpResponseMessage response, string part, long limit, byte[] magic, CancellationToken ct)
    {
        try { await AppendAsync(response, part, 0, limit, ct); }
        catch (IOException) { return false; }
        return await StartsWithAsync(part, magic, ct);
    }

    // A new file, never through whatever (a link included) sits at that name: the old entry goes, then O_EXCL creates.
    private static FileStream NewFile(string path)
    {
        Discard(path);
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
    }

    private static void Discard(string part)
    {
        try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // The libraries whose folders hold the save folder; empty means Jellyfin will not see the files.
    public IReadOnlyList<string> Libraries() => Folder is not { } root ? [] : library.GetVirtualFolders()
        .Where(v => v.Locations.Any(l => MusicPaths.Root(l) is { } location && (root == location || root.StartsWith(location + Path.DirectorySeparatorChar, StringComparison.Ordinal))))
        .Select(v => v.Name).ToArray();

    // False when a scan is already running, so the caller asks again afterwards.
    private bool Scan()
    {
        if (Libraries().Count == 0 || Folder is not { } root) return true;
        if (library.IsScanRunning) return false;
        _ = Task.Run(async () =>
        {
            using var coordinator = new FaserF.Jellyfin.Common.Library.DebouncedRefreshCoordinator(library);
            coordinator.ReportChangedPath(root);
            await coordinator.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        });
        return true;
    }

    public override void Dispose()
    {
        wake.Dispose();
        base.Dispose();
    }
}
