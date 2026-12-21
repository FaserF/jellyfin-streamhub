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

// Starred albums kept as FLAC files in a normal Jellyfin music library, so they play offline and in any music app.
// One album at a time, one song every 20 seconds: the catalog limits each address, and this is not urgent.
public sealed partial class MusicSaver(SafeHttp http, MusicCatalog catalog, MusicLibraryStore store, MusicCache songs, ILibraryManager library,
    IUserDataManager userData, IUserManager users, ILogger<MusicSaver> logger) : BackgroundService
{
    public const string Queued = "queued", Saving = "saving", Saved = "saved", Failed = "failed";
    private static readonly TimeSpan Pace = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Busy = TimeSpan.FromMinutes(5);
    private const int BusyLimit = 6;
    // One user starring a whole discography must not hold everyone else up for weeks, or fill the disk.
    public const int QueueLimit = 200;
    private const long MinimumFree = 5L * 1024 * 1024 * 1024;
    private const string Marker = ".StreamHub-release";
    private sealed class DiskFullException() : ProviderException("The music library disk is nearly full, so saving is paused. It carries on once there is space.");
    private int turn;
    private readonly SemaphoreSlim wake = new(0, int.MaxValue);
    private DateTime lastFetch;

    public static string? Folder => MusicPaths.Root(StreamingRuntime.Config.MusicLibraryFolder);
    public const string NotWritable = "Jellyfin cannot write to the music library folder. If Jellyfin runs in a container, the folder may be mounted read-only.";

    // Whether Jellyfin can make the folder and write a file in it.
    public static bool Writable(string folder)
    {
        var probe = Path.Combine(folder, ".StreamHub-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    public static bool Enabled => MusicChannel.IsAvailable && Folder is not null;

    public async Task QueueAsync(Guid user, MusicRelease release, CancellationToken ct)
    {
        if (!Enabled) return;
        await store.UpdateAsync(user, l =>
        {
            var known = l.Saves.FindIndex(s => s.ReleaseId == release.Id);
            if (known >= 0 && l.Saves[known].State is Queued or Saving or Saved) return;
            if (known >= 0) l.Saves.RemoveAt(known);
            var full = l.Saves.Count(s => s.State is Queued or Saving) >= QueueLimit;
            l.Saves.Insert(0, new MusicSave(release.Id, release.Title, string.Join(", ", release.Artists.Select(a => a.Name)), full ? Failed : Queued, 0,
                release.TrackCount ?? release.Tracks.Count, full ? $"{QueueLimit} albums are already waiting. Star this one again once they are saved." : null, DateTime.UtcNow));
        }, ct);
        wake.Release();
    }

    // Unstarring stops a save that has not finished. Files already written stay; they are the user's now, and
    // starring the album again only fetches what is missing.
    public Task CancelAsync(Guid user, IReadOnlyCollection<string> releases, CancellationToken ct) => releases.Count == 0 ? Task.CompletedTask
        : store.UpdateAsync(user, l => l.Saves.RemoveAll(s => releases.Contains(s.ReleaseId)), ct);

    public async Task<int> QueueStarredAsync(CancellationToken ct)
    {
        var count = 0;
        foreach (var user in Users())
            foreach (var star in (await store.ReadAsync(user, ct)).StarredAlbums)
            {
                await QueueAsync(user, star.Release, ct);
                count++;
            }
        return count;
    }

    public static IEnumerable<Guid> Users() => (StreamingRuntime.Config.AllowedUserIds).Select(id => Guid.TryParse(id, out var g) ? g : Guid.Empty)
        .Where(StreamingRuntime.Allows).Distinct();

    public override Task StartAsync(CancellationToken ct)
    {
        userData.UserDataSaved += OnUserDataSaved;
        return base.StartAsync(ct);
    }

    public override Task StopAsync(CancellationToken ct)
    {
        userData.UserDataSaved -= OnUserDataSaved;
        return base.StopAsync(ct);
    }

    // A star from a Subsonic app shows as a heart on the album in Jellyfin too. The handler below sees the
    // change, finds the store already matches, and does nothing more.
    // Jellyfin keys channel items by external ID, so an album has one item per place it was listed: search, Starred,
    // and the page of each of its artists.
    public async Task MirrorAsync(Guid user, IReadOnlyCollection<string> releases, bool favourite, CancellationToken ct)
    {
        if (releases.Count == 0 || users.GetUserById(user) is not { } account) return;
        foreach (var id in releases)
        {
            IEnumerable<string> scopes = ["search", "starred"];
            try { scopes = scopes.Concat((await catalog.ReleaseAsync(id, ct)).Artists.Select(a => a.Id)); }
            catch (Exception ex) when (ex is ProviderException or HttpRequestException or System.Text.Json.JsonException) { }
            foreach (var item in scopes.Select(scope => library.GetItemById(library.GetNewItemId($"album/{scope}/{id}{MusicChannel.ChannelName}16", typeof(MediaBrowser.Controller.Entities.Audio.MusicAlbum)))).OfType<BaseItem>())
            {
                var data = userData.GetUserData(account, item);
                if (data is null || data.IsFavorite == favourite) continue;
                data.IsFavorite = favourite;
                userData.SaveUserData(account, item, data, UserDataSaveReason.UpdateUserRating, ct);
            }
        }
    }

    // A heart on a song is the same as a track star in a Subsonic app. Setting a state that is already stored does nothing,
    // so the Subsonic star that Jellyfin mirrors back does not loop.
    private async Task StarTrackAsync(Guid user, string releaseId, string trackId, bool favourite)
    {
        try
        {
            var starred = (await store.ReadAsync(user, default)).StarredTracks.Any(s => s.Track.Id == trackId);
            if (favourite == starred) return;
            if (!favourite)
            {
                await store.UpdateAsync(user, l => l.StarredTracks.RemoveAll(s => s.Track.Id == trackId), default);
                return;
            }
            var release = await catalog.ReleaseAsync(releaseId, default);
            var track = release.Tracks.FirstOrDefault(t => t.Id == trackId) ?? throw new ProviderException("Song not in its album.");
            await store.UpdateAsync(user, l =>
            {
                l.StarredTracks.RemoveAll(s => s.Track.Id == trackId);
                l.StarredTracks.Insert(0, new MusicPlay(track, release.Title, DateTime.UtcNow));
            }, default);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or TaskCanceledException)
        {
            logger.LogWarning("StreamHub could not star a song from a favourite ({ErrorType})", ex.GetType().Name);
        }
    }

    // A heart on a channel album in Jellyfin is the same as a star in a Subsonic app.
    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (e.SaveReason is not (UserDataSaveReason.UpdateUserRating or UserDataSaveReason.UpdateUserData) || e.Item is not { } item || e.UserData is not { } data
            || item.ChannelId != library.GetNewItemId("Channel " + MusicChannel.ChannelName, typeof(Channel))
            || !StreamingRuntime.Allows(e.UserId)) return;
        var (user, favourite) = (e.UserId, data.IsFavorite);
        if (item.ExternalId?.Split('/') is ["track", _, var trackRelease, var trackId] && MusicCatalog.IsId(trackRelease) && trackId.Length > 0)
        {
            _ = Task.Run(() => StarTrackAsync(user, trackRelease, trackId, favourite));
            return;
        }
        if (item.ExternalId?.Split('/') is not ["album", _, var releaseId] || !MusicCatalog.IsId(releaseId)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var starred = (await store.ReadAsync(user, default)).StarredAlbums.Any(s => s.Release.Id == releaseId);
                if (favourite == starred) return;
                if (!favourite)
                {
                    await store.UpdateAsync(user, l => l.StarredAlbums.RemoveAll(s => s.Release.Id == releaseId), default);
                    await CancelAsync(user, [releaseId], default);
                    return;
                }
                var release = await catalog.ReleaseAsync(releaseId, default);
                await store.UpdateAsync(user, l => l.StarredAlbums.Insert(0, new MusicStarredAlbum(release with { Tracks = [] }, DateTime.UtcNow)), default);
                await QueueAsync(user, release, default);
            }
            catch (Exception ex) when (ex is ProviderException or HttpRequestException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or TaskCanceledException)
            {
                logger.LogWarning("StreamHub could not star an album from a favourite ({ErrorType})", ex.GetType().Name);
            }
        });
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Saves interrupted by a restart pick up where they were; finished files are skipped.
        var scan = false;
        while (!stop.IsCancellationRequested)
        {
            (Guid User, MusicSave Save)? next = null;
            // An exception leaving a background service stops Jellyfin itself, so none may.
            try
            {
                // Each album shows up as soon as it is saved; a scan already running means another one after it.
                if (scan) scan = !Scan();
                // Albums are saved from Monochrome's audio; with it switched off they wait in the queue.
                if (!MusicAudio.MonochromeOn)
                {
                    await wake.WaitAsync(TimeSpan.FromMinutes(5), stop);
                    continue;
                }
                if ((next = await NextAsync(stop)) is not var (user, save))
                {
                    await wake.WaitAsync(scan ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(30), stop);
                    continue;
                }
                scan |= await SaveAsync(user, save, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (DiskFullException ex) when (next is var (user, save))
            {
                logger.LogWarning("StreamHub music library: the disk is nearly full, saving paused");
                try { await SetAsync(user, save.ReleaseId, s => s with { State = Queued, Note = ex.Message }); } catch (Exception) { }
                await wake.WaitAsync(TimeSpan.FromMinutes(30), stop).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                logger.LogWarning("StreamHub could not save an album to the music library ({ErrorType})", ex.GetType().Name);
                if (next is not var (user, save)) { await Task.Delay(TimeSpan.FromMinutes(1), stop).ContinueWith(_ => { }, TaskScheduler.Default); continue; }
                try { await SetAsync(user, save.ReleaseId, s => s with { State = Failed, Note = ex is ProviderException ? ex.Message : "Saving failed. Star the album again to retry." }); }
                catch (Exception) { await Task.Delay(TimeSpan.FromMinutes(1), stop).ContinueWith(_ => { }, TaskScheduler.Default); }
            }
        }
    }

    private async Task<(Guid, MusicSave)?> NextAsync(CancellationToken ct)
    {
        if (!Enabled) return null;
        // Users take turns, one album each.
        var users = Users().ToArray();
        for (var i = 0; i < users.Length; i++)
        {
            var user = users[(turn + i) % users.Length];
            if ((await store.ReadAsync(user, ct)).Saves.Where(s => s.State is Queued or Saving).MinBy(s => s.Queued) is not { } save) continue;
            turn = (turn + i + 1) % users.Length;
            return (user, save);
        }
        return null;
    }

    private Task SetAsync(Guid user, string releaseId, Func<MusicSave, MusicSave> change) => store.UpdateAsync(user, l =>
    {
        var index = l.Saves.FindIndex(s => s.ReleaseId == releaseId);
        if (index >= 0) l.Saves[index] = change(l.Saves[index]);
    }, default);

    private async Task<bool> Wanted(Guid user, string releaseId, CancellationToken ct) => Enabled && StreamingRuntime.Allows(user)
        && (await store.ReadAsync(user, ct)).Saves.Any(s => s.ReleaseId == releaseId && s.State is Queued or Saving);

    private async Task<bool> SaveAsync(Guid user, MusicSave save, CancellationToken ct)
    {
        var root = Folder ?? throw new ProviderException("No music library folder is set.");
        if (!Writable(root)) throw new ProviderException(NotWritable + " Fix that, then press \"Save every starred album now\".");
        var release = await catalog.ReleaseAsync(save.ReleaseId, ct);
        if (release.Tracks.Count == 0) throw new ProviderException("The catalog lists no tracks for this album.");
        // The folder notes which release filled it, so another edition of the same album gets its own.
        var folder = MusicPaths.Album(root, release);
        var owner = Path.Combine(folder, Marker);
        if (File.Exists(owner) && (await File.ReadAllTextAsync(owner, ct)).Trim() != release.Id) folder = MusicPaths.Album(root, release, edition: true);
        MusicPaths.RefuseLinks(root, folder);
        Directory.CreateDirectory(folder);
        MusicPaths.RefuseLinks(root, folder);
        // Temporary files left by a crash or a restart mid-song.
        foreach (var stale in Directory.EnumerateFiles(folder, ".StreamHub-*.part*").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
            Discard(stale);
        if (!File.Exists(owner = Path.Combine(folder, Marker)) && new FileInfo(owner).LinkTarget is null)
            try
            {
                await using var marker = new FileStream(owner, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await marker.WriteAsync(System.Text.Encoding.UTF8.GetBytes(release.Id), ct);
            }
            // Another save of this album made it a moment ago.
            catch (IOException) when (File.Exists(owner)) { }
        await SetAsync(user, save.ReleaseId, s => s with { State = Saving, Total = release.Tracks.Count, Title = release.Title });
        await CoverAsync(release, folder, ct);
        var discs = release.Tracks.Select(t => t.Disc ?? 1).Distinct().Count() > 1;
        var done = 0;
        foreach (var track in release.Tracks)
        {
            if (!await Wanted(user, save.ReleaseId, ct)) return done > 0;
            var path = MusicPaths.Track(folder, track, discs);
            var drive = new DriveInfo(folder);
            if (drive.AvailableFreeSpace < Math.Clamp(drive.TotalSize / 20, MinimumFree, 10 * MinimumFree)) throw new DiskFullException();
            // The recording that plays is the one kept: with "prefer explicit", a clean edit's explicit original.
            if (!File.Exists(path))
                await SongAsync(MusicCatalog.PreferExplicit ? await catalog.ExplicitAsync(track, ct) : track, path, MusicTags.For(release, track), ct);
            done++;
            await SetAsync(user, save.ReleaseId, s => s with { Saved = done });
        }
        await SetAsync(user, save.ReleaseId, s => s with { State = Saved, Note = null, Finished = DateTime.UtcNow });
        logger.LogInformation("StreamHub saved album {Release} to the music library", save.ReleaseId);
        return true;
    }
}
