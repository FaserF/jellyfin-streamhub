using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed record MusicArtistRef(string Id, string Name);
public sealed record MusicTrack(string Id, string Title, IReadOnlyList<MusicArtistRef> Artists, string ReleaseId, string? Artwork, int? DurationMs,
    string? Isrc, bool Explicit, int? Disc, int? Number);
public sealed record MusicRelease(string Id, string Title, IReadOnlyList<MusicArtistRef> Artists, string Type, DateTime? Date, string? Label,
    string? Artwork, int? TrackCount, IReadOnlyList<MusicTrack> Tracks);
public sealed record MusicArtistPage(string Id, string Name, string? Image, string Bio, IReadOnlyList<MusicTrack> TopTracks, IReadOnlyList<MusicRelease> Releases);
public sealed record MusicResults(IReadOnlyList<MusicTrack> Tracks, IReadOnlyList<MusicRelease> Releases, IReadOnlyList<MusicArtistPage> Artists);

// Lossless catalog: Monochrome's tracks API. Search and release JSON, and GET /track/<id> answers
// with the FLAC itself (16/44.1, some masters 24 bit; byte ranges, immutable), so a stream needs no resolving step.
public sealed partial class MusicCatalog(SafeHttp http, MusicMetadataStore? disk = null, ILogger<MusicCatalog>? logger = null, MonochromeHealth? health = null) : IDisposable
{
    public const string DefaultApi = "https://tracks.monochrome.st/";
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 8000 });
    // Songs the catalog has described in any answer (search hits, top tracks, album tracks), by id. A queue or a
    // scrobble of a song from a search then needs no lookup of its whole album.
    private readonly MemoryCache tracks = new(new MemoryCacheOptions { SizeLimit = 20_000 });
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<object>> loading = new();
    private readonly Origin mono = new(20, TimeSpan.FromSeconds(10), (health ?? new MonochromeHealth(probed: false)).Breaker);
    private readonly Origin deezer = new(40, TimeSpan.FromSeconds(5), new CatalogBreaker { Name = "Deezer catalog", Logger = logger });
    // Refreshes of stored copies run behind the answer; two at most, and only while foreground calls have room.
    private readonly SemaphoreSlim refreshes = new(2, 2);
    // On a bad day the catalog answers after 20-30 s and Cloudflare gives up at about 40 s with a 522. A call may
    // take that long, so a slow answer still lands in the cache; a caller waits less, so an app (or the proxy in
    // front of Jellyfin, usually 60 s) gets an answer it can show, and its retry finds the cached result.
    private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan CallerLimit = TimeSpan.FromSeconds(25);
    private int Revision => StreamingRuntime.Config.CacheRevision;
    private TimeSpan Lifetime => TimeSpan.FromMinutes(Math.Clamp(StreamingRuntime.Config.MetadataCacheMinutes, 1, 1440));

    // A self-hosted or mirror instance can replace the default. Only a bare https origin on 443 is
    // accepted, because its host joins the fixed list of sites SafeHttp talks to by name.
    public static Uri? ParseApi(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new Uri(DefaultApi);
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0 || uri.Port != 443
            || uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.') || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        return new Uri("https://" + uri.IdnHost.ToLowerInvariant() + "/");
    }
    public static Uri? Api => ParseApi(StreamingRuntime.Config.MusicApiUrl);
    public static string ApiHost => Api?.IdnHost ?? "";
    // A song, album or artist ID: the catalog's own (digits), or Deezer's with its prefix.
    public static bool IsId(string? id) => IsMonochrome(id) || Deezer.IsId(id);
    public static bool IsMonochrome(string? id) => id is not null && Regex.IsMatch(id, @"\A[0-9]{15,20}\z", RegexOptions.None, TimeSpan.FromSeconds(1));
    public static string ValidateId(string? id) => IsId(id) ? id! : throw new ProviderException("Invalid music identifier.");
    public static Uri StreamUri(string trackId) => new(Api ?? throw new ProviderException("The music API address is invalid."),
        "track/" + (IsMonochrome(trackId) ? trackId : throw new ProviderException("Invalid music identifier.")));
    // Whether a stream address is the catalog's FLAC for some song.
    public static bool IsStream(Uri uri) => Api is { } api && uri.Scheme == "https" && uri.IdnHost == api.IdnHost && uri.IsDefaultPort && uri.Query.Length == 0
        && uri.AbsolutePath.StartsWith("/track/", StringComparison.Ordinal) && IsMonochrome(uri.AbsolutePath["/track/".Length..]);
    public static bool Fallback => StreamingRuntime.Config.EnableDeezer != false;
    public static bool DeezerFirst => StreamingRuntime.Ordered(StreamingRuntime.Config.MusicSearchOrder, "monochrome", "deezer")[0] == "deezer";

    // While the catalog searches slower than this, Deezer answers instead. The catalog's answer still lands in the
    // cache, but the same words keep getting Deezer's for a while, so paging through results stays consistent.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);

    public async Task<MusicResults> SearchAsync(string query, CancellationToken ct)
    {
        var text = query.Trim();
        if (text.Length is < 2 or > 100) return new MusicResults([], [], []);
        if (!Fallback) return await MonochromeSearchAsync(text, ct);
        // Ranked first, Deezer answers every search, and the catalog only when Deezer cannot.
        if (DeezerFirst)
        {
            try { return await DeezerSearchAsync(text, ct); }
            catch (Exception ex) when (ex is ProviderException or HttpRequestException or JsonException && !ct.IsCancellationRequested) { return await MonochromeSearchAsync(text, ct); }
        }
        var picked = $"{Revision}/picked/{text.ToLowerInvariant()}";
        Task<MusicResults>? first = null;
        if (!cache.TryGetValue(picked, out _) && (!Down || HasSearch(text)))
        {
            first = MonochromeSearchAsync(text, ct);
            if (HasSearch(text)) return await first;
            await Task.WhenAny(first, Task.Delay(Patience, ct));
            ct.ThrowIfCancellationRequested();
            if (first.IsCompletedSuccessfully) return first.Result;
        }
        try
        {
            var results = await DeezerSearchAsync(text, ct);
            cache.Set(picked, true, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30) });
            _ = first?.ContinueWith(done => _ = done.Exception, TaskScheduler.Default);
            return results;
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or JsonException && !ct.IsCancellationRequested)
        {
            return await (first ?? MonochromeSearchAsync(text, ct));
        }
    }

    private Task<MusicResults> MonochromeSearchAsync(string text, CancellationToken ct) => CachedAsync(mono, "search/" + text.ToLowerInvariant(), TimeSpan.FromMinutes(30),
        () => QueryAsync(mono, "search?q=" + Uri.EscapeDataString(text)), ParseSearch, null, null, ct);

    private Task<MusicResults> DeezerSearchAsync(string text, CancellationToken ct) => CachedAsync(deezer, "dz/search/" + text.ToLowerInvariant(), TimeSpan.FromMinutes(30),
        () => DeezerAsync(Uri.EscapeDataString(text), ("tracks", "search?limit=25&q="), ("albums", "search/album?limit=25&q="), ("artists", "search/artist?limit=10&q=")),
        Deezer.ParseSearch, null, null, ct);

    // Songs by artist and title, asked of Deezer, whose search finds a named song far more reliably than the catalog's.
    // For playlist import; nothing when Deezer is switched off. Its songs play like any other Deezer song.
    public async Task<IReadOnlyList<MusicTrack>> SongSearchAsync(string artist, string title, CancellationToken ct)
    {
        var query = (artist.Trim() + " " + title.Trim()).Trim();
        if (!Fallback || artist.Trim().Length == 0 || title.Trim().Length == 0 || query.Length > 200) return [];
        return (await CachedAsync(deezer, "dz/song/" + query.ToLowerInvariant(), TimeSpan.FromHours(6),
            () => DeezerAsync(Uri.EscapeDataString(query), ("tracks", "search?limit=15&q=")), Deezer.ParseSearch, null, null, ct)).Tracks;
    }

    public Task<MusicRelease> ReleaseAsync(string id, CancellationToken ct) => Deezer.IsId(ValidateId(id))
        ? CachedAsync(deezer, "dz/release/" + id, Lifetime, () => DeezerAsync("", ("album", $"album/{Deezer.Number(id)}"), ("tracks", $"album/{Deezer.Number(id)}/tracks?limit=500")),
            Deezer.ParseRelease, "release", id, ct)
        : CachedAsync(mono, "release/" + id, Lifetime, () => QueryAsync(mono, "releases/" + id), ParseRelease, "release", id, ct);

    public MusicTrack? KnownTrack(string trackId) => tracks.TryGetValue<MusicTrack>(trackId, out var track) ? track : null;

    private void Learn(object value)
    {
        IEnumerable<MusicTrack> found = value switch
        {
            MusicResults results => results.Tracks,
            MusicArtistPage artist => artist.TopTracks,
            MusicRelease release => release.Tracks.Select(t => t with { Artwork = t.Artwork ?? release.Artwork }),
            _ => []
        };
        foreach (var track in found)
            tracks.Set(track.Id, track, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromDays(1) });
    }

    // Whether a lookup would be answered without asking the catalog: fresh, or a stored copy that answers at once.
    public bool HasRelease(string id) => IsId(id) && (Known(Key("release", id)) || disk?.Has("release", id) == true);
    public bool HasArtist(string id) => IsId(id) && (Known(Key("artist", id)) || disk?.Has("artist", id) == true);
    private static string Key(string kind, string id) => (Deezer.IsId(id) ? "dz/" : "") + kind + "/" + id;
    private bool HasSearch(string text) => Known("search/" + text.Trim().ToLowerInvariant());
    private bool Known(string key) => cache.TryGetValue($"{Revision}/{key}", out _) || cache.TryGetValue(Stale(key), out _);
    private string Stale(string key) => $"stale/{Revision}/{ApiHost}/{key}";
    // Not healthy: down, or not yet answering quickly for long enough. Lookups then use stored copies or fail at once.
    public bool Down => mono.Down;
    public SourceStatus DeezerStatus(DateTime now) => deezer.Breaker.Status(now);
    // Whether lookups of this ID would wait on a catalog counted as down.
    // No ID means a search, which Deezer answers while the catalog is down.
    public bool DownFor(string? id) => id is null ? mono.Down && (!Fallback || deezer.Down) : Deezer.IsId(id) ? deezer.Down : mono.Down;
    public bool SpareFor(string? id) => (id is null && mono.Down || Deezer.IsId(id)) ? deezer.Spare : mono.Spare;
    // Covers come from either catalog's image host; only that one being down stops a fetch.
    public bool DownForArt(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IdnHost == Deezer.ImageHost ? deezer.Down : mono.Down;
    // Extras (explicit twins in a list, album names on search hits) only spend the catalog budget while at
    // least half of it is free. Apps that search as you type would otherwise starve opening an album or playing.
    public bool Spare => mono.Spare;

    public Task<MusicArtistPage> ArtistAsync(string id, CancellationToken ct) => Deezer.IsId(ValidateId(id))
        ? CachedAsync(deezer, "dz/artist/" + id, Lifetime, () => DeezerAsync("", ("artist", $"artist/{Deezer.Number(id)}"), ("top", $"artist/{Deezer.Number(id)}/top?limit=25"),
            ("albums", $"artist/{Deezer.Number(id)}/albums?limit=100")), Deezer.ParseArtist, "artist", id, ct)
        : CachedAsync(mono, "artist/" + id, Lifetime, () => QueryAsync(mono, "artists/" + id), ParseArtist, "artist", id, ct);

    // The catalog's copy of a song found through Deezer, which has no audio of its own: same ISRC, or the same
    // title, artist and length. Answers, found or not, are kept a while, so an album's songs ask once each.
    private readonly MemoryCache twins = new(new MemoryCacheOptions { SizeLimit = 20_000 });

    public string? KnownTwin(string trackId) => IsMonochrome(trackId) ? trackId : twins.TryGetValue<string>(trackId, out var twin) && twin!.Length > 0 ? twin : null;

    public async Task<string?> TwinAsync(MusicTrack track, CancellationToken ct)
    {
        if (IsMonochrome(track.Id)) return track.Id;
        if (twins.TryGetValue<string>(track.Id, out var known)) return known!.Length > 0 ? known : null;
        if (Down) throw new CatalogDownException();
        if (track.Artists.Count == 0) return null;
        var results = await MonochromeSearchAsync(track.Title + " " + track.Artists[0].Name, ct);
        var twin = Twin(track, results.Tracks)?.Id;
        twins.Set(track.Id, twin ?? "", new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = twin is null ? TimeSpan.FromMinutes(30) : TimeSpan.FromDays(1) });
        return twin;
    }

    public static MusicTrack? Twin(MusicTrack track, IEnumerable<MusicTrack> candidates)
    {
        var mine = candidates.Where(c => IsMonochrome(c.Id)).ToArray();
        if (track.Isrc is not null && mine.FirstOrDefault(c => c.Isrc == track.Isrc) is { } same) return same;
        var title = MusicAudio.Normalize(track.Title);
        var artist = MusicAudio.Normalize(track.Artists.FirstOrDefault()?.Name ?? "");
        return mine.Where(c => MusicAudio.Normalize(c.Title) == title && c.Artists.Any(a => MusicAudio.Normalize(a.Name) == artist)
                && c.DurationMs is int x && track.DurationMs is int y && Math.Abs(x - y) <= 2000)
            .OrderByDescending(c => c.Explicit == track.Explicit).FirstOrDefault();
    }

    // A recording by its ISRC, through Deezer's lookup. Like every Deezer song it plays the catalog's FLAC of the
    // same recording. Null when Deezer is switched off or does not know the code.
    public async Task<MusicTrack?> ByIsrcAsync(string isrc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Fallback || !Regex.IsMatch(isrc, @"\A[A-Z0-9]{12}\z", RegexOptions.None, TimeSpan.FromSeconds(1))) return null;
        try
        {
            using var document = JsonDocument.Parse(await QueryAsync(deezer, new Uri(Deezer.Api, "track/isrc:" + isrc)));
            return Deezer.ParseTrack(document.RootElement) is { } track && track.Isrc == isrc ? track : null;
        }
        catch (SourceStatusException missing) when (missing.Status is 400 or 404) { return null; }
    }

    // The search hit that is the same song: same title and artist (accents, case and punctuation aside) and a length
    // within three seconds; without a length to compare, title and artist alone. Explicit copies first.
    public static MusicTrack? BestMatch(string title, string artist, int? durationMs, IEnumerable<MusicTrack> candidates)
    {
        var want = PlainTitle(title);
        return candidates.Where(c => PlainTitle(c.Title) == want && SameArtist(artist, c.Artists)
                && (durationMs is null || c.DurationMs is null || Math.Abs(c.DurationMs.Value - durationMs.Value) <= 3000))
            .OrderByDescending(c => c.Explicit).ThenBy(c => durationMs is int d && c.DurationMs is int x ? Math.Abs(x - d) : int.MaxValue).FirstOrDefault();
    }

    // Titles as one song: accents, case, punctuation, "(feat. ...)", "(Remastered)" and anything after " - " aside.
    public static bool SameTitle(string a, string b) => PlainTitle(a) == PlainTitle(b);
    private static string PlainTitle(string text) => MusicAudio.Normalize(Regex.Replace(text, @"\s*[(\[]\s*(?:feat\.?|ft\.?|with|remaster(?:ed)?[^)\]]*|\d{4} remaster[^)\]]*)[^)\]]*[)\]]", "",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Split(" - ")[0]);

    // The same artist, spaces aside ("宮﨑 歩" and "宮﨑歩"), or one of several credited as one name ("I.ADORE/R01").
    public static bool SameArtist(string wanted, IEnumerable<MusicArtistRef> artists)
    {
        static string Key(string name) => MusicAudio.Normalize(name).Replace(" ", "", StringComparison.Ordinal);
        var want = Key(wanted);
        return want.Length > 0 && artists.Any(a => Key(a.Name) == want || a.Name.Contains('/') && a.Name.Split('/').Any(part => Key(part) == want));
    }

    public async Task<MusicTrack> TrackAsync(string releaseId, string trackId, CancellationToken ct)
        => (await ReleaseAsync(releaseId, ct)).Tracks.FirstOrDefault(t => t.Id == ValidateId(trackId)) ?? throw new ProviderException("This track is unavailable.");

    // Labels publish an edited copy next to the explicit one: same title, artists and length, its own ISRC.
    // Only tracks carry the flag (every release says explicit: false), so albums are judged by their tracks.
    public static bool PreferExplicit => StreamingRuntime.Config.MusicPreferExplicit;
    private static string Song(string title) => Regex.Replace(title.ToLowerInvariant(), @"\s*[(\[-]\s*(?:clean|edited|radio edit)(?: version)?\s*[)\]]?\s*\z", "",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Trim();
    private static string Credits(IReadOnlyList<MusicArtistRef> artists) => string.Join(",", artists.Select(a => a.Id).Order(StringComparer.Ordinal));
    public static bool SameSong(MusicTrack a, MusicTrack b) => a.Id != b.Id && a.Artists.Count > 0 && Song(a.Title) == Song(b.Title)
        && Credits(a.Artists) == Credits(b.Artists) && a.DurationMs is int x && b.DurationMs is int y && Math.Abs(x - y) <= 2000;
    // The same recording also turns up once per release it is on; its ISRC tells.
    public static IReadOnlyList<MusicTrack> WithoutCleanCopies(IReadOnlyList<MusicTrack> tracks)
        => tracks.Where(t => t.Explicit || !tracks.Any(e => e.Explicit && SameSong(e, t))).DistinctBy(t => t.Isrc ?? t.Id).ToArray();

    // A clean track reached through a list that had no twin (top tracks, an edited album, history) plays the explicit recording.
    // patience bounds the wait on playback paths; the search carries on and is cached for next time.
    public async Task<MusicTrack> ExplicitAsync(MusicTrack track, CancellationToken ct, TimeSpan? patience = null)
    {
        // Deezer lists carry both edits themselves, so only the catalog's own songs are looked up.
        if (track.Explicit || track.Artists.Count == 0 || !IsMonochrome(track.Id)) return track;
        try
        {
            var results = await MonochromeSearchAsync(track.Title + " " + track.Artists[0].Name, ct).WaitAsync(patience ?? Timeout.InfiniteTimeSpan, ct);
            return results.Tracks.FirstOrDefault(t => t.Explicit && SameSong(t, track)) ?? track;
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or JsonException or RegexMatchTimeoutException or TimeoutException
            or OperationCanceledException && !ct.IsCancellationRequested) { return track; }
    }

    // A list can hold a clean edit whose explicit twin it does not contain (a search that matched only the
    // edit, an artist's top tracks). The first few are looked up, so lists show what will actually play.
    // Extras like these get a few seconds in all, however slow the catalog is: a list a moment less polished beats
    // one that arrives after the app gave up. What is looked up keeps loading and is there next time.
    public static readonly TimeSpan ExtraTime = TimeSpan.FromSeconds(5);
    private static TimeSpan Left(DateTime deadline) => deadline - DateTime.UtcNow is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

    public async Task<IReadOnlyList<MusicTrack>> ExplicitTracksAsync(IReadOnlyList<MusicTrack> tracks, CancellationToken ct, int lookups = 5)
    {
        if (!PreferExplicit) return tracks;
        var kept = WithoutCleanCopies(tracks).ToArray();
        var deadline = DateTime.UtcNow + ExtraTime;
        for (var i = 0; i < kept.Length && lookups > 0; i++)
        {
            if (kept[i].Explicit || kept[i].Artists.Count == 0 || !IsMonochrome(kept[i].Id)) continue;
            var cached = HasSearch(kept[i].Title + " " + kept[i].Artists[0].Name);
            if (!cached && (!Spare || Down || Left(deadline) == TimeSpan.Zero)) break;
            lookups--;
            kept[i] = await ExplicitAsync(kept[i], ct, cached ? null : Left(deadline));
        }
        return kept.DistinctBy(t => t.Isrc ?? t.Id).ToArray();
    }

    // Same title, artists, type and length: load the copies (a few, cached) and drop the ones with no explicit track.
    public async Task<IReadOnlyList<MusicRelease>> WithoutCleanCopiesAsync(IReadOnlyList<MusicRelease> releases, CancellationToken ct)
    {
        var clean = new HashSet<string>();
        var deadline = DateTime.UtcNow + ExtraTime;
        foreach (var group in releases.GroupBy(r => (Song(r.Title), Credits(r.Artists), r.Type, r.TrackCount)).Where(g => g.Count() > 1).Take(5))
        {
            var loaded = new List<(string Id, bool Explicit)>();
            foreach (var release in group.Take(4))
            {
                if (release.Tracks.Count == 0 && !HasRelease(release.Id) && (!Spare || Down || Left(deadline) == TimeSpan.Zero)) { loaded.Clear(); break; }
                try
                {
                    var full = release.Tracks.Count > 0 ? release : await ReleaseAsync(release.Id, ct).WaitAsync(HasRelease(release.Id) ? Timeout.InfiniteTimeSpan : Left(deadline), ct);
                    loaded.Add((release.Id, full.Tracks.Any(t => t.Explicit)));
                }
                catch (Exception ex) when (ex is ProviderException or HttpRequestException or JsonException or TimeoutException
                    or OperationCanceledException && !ct.IsCancellationRequested) { loaded.Clear(); break; }
            }
            if (loaded.Any(r => r.Explicit)) clean.UnionWith(loaded.Where(r => !r.Explicit).Select(r => r.Id));
        }
        return clean.Count == 0 ? releases : releases.Where(r => !clean.Contains(r.Id)).ToArray();
    }

    // Fresh copies answer first. Then a stored one (memory, or disk for releases and artists) answers at once while
    // a refresh runs behind it, so a slow or broken catalog costs nothing for anything seen before. Only what was
    // never seen waits for the catalog, and while it is counted as down that fails at once.
    private async Task<T> CachedAsync<T>(Origin origin, string key, TimeSpan lifetime, Func<Task<string>> fetch, Func<string, T> parse, string? kind, string? id,
        CancellationToken ct) where T : class
    {
        if (cache.TryGetValue<T>($"{Revision}/{key}", out var found)) return found!;
        if (Stored(key, parse, kind, id) is { } stored)
        {
            if (origin.Spare && !origin.Down && origin.Flight.CurrentCount > 3) _ = RefreshAsync(key, lifetime, fetch, parse, kind, id);
            return stored;
        }
        try { return (T)await LoadAsync(key, lifetime, fetch, parse, kind, id).WaitAsync(CallerLimit, ct); }
        catch (TimeoutException) { throw new ProviderException("The music catalog is answering slowly right now. Please try again in a moment."); }
    }

}
