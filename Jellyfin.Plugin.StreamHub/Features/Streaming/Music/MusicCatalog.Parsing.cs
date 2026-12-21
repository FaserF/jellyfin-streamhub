using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

public sealed partial class MusicCatalog
{
    private T? Stored<T>(string key, Func<string, T> parse, string? kind, string? id) where T : class
    {
        if (cache.TryGetValue<T>(Stale(key), out var stale)) return stale;
        if (kind is null || id is null || disk?.Read(kind, id) is not { } json) return null;
        try
        {
            var value = parse(json);
            cache.Set(Stale(key), value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) });
            Learn(value);
            return value;
        }
        catch (Exception ex) when (ex is ProviderException or JsonException or RegexMatchTimeoutException)
        {
            disk?.Forget(kind, id);
            return null;
        }
    }

    private async Task RefreshAsync<T>(string key, TimeSpan lifetime, Func<Task<string>> fetch, Func<string, T> parse, string? kind, string? id) where T : class
    {
        if (!refreshes.Wait(0)) return;
        try { await LoadAsync(key, lifetime, fetch, parse, kind, id); }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or JsonException or IOException or OperationCanceledException
            or RegexMatchTimeoutException) { }
        finally { refreshes.Release(); }
    }

    // Requests that arrive together for the same thing share one catalog call. It runs on its own deadline, not a
    // caller's, so an app that gives up early still leaves the answer cached for its retry.
    private Task<object> LoadAsync<T>(string key, TimeSpan lifetime, Func<Task<string>> fetch, Func<string, T> parse, string? kind, string? id) where T : class
    {
        var slot = $"{Revision}/{key}";
        var shared = loading.GetOrAdd(slot, name =>
        {
            var call = Task.Run(async () =>
            {
                var json = await fetch();
                var value = parse(json);
                Learn(value);
                cache.Set(slot, value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = lifetime });
                cache.Set(Stale(key), value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) });
                if (kind is not null && id is not null && disk is not null) await disk.WriteAsync(kind, id, json);
                return (object)value;
            });
            // Also observes the failure of a call every caller gave up on.
            _ = call.ContinueWith(done => { _ = done.Exception; loading.TryRemove(new KeyValuePair<string, Task<object>>(slot, done)); }, TaskScheduler.Default);
            return call;
        });
        // A call that failed at once (catalog counted as down) can finish before GetOrAdd publishes it, after its
        // own removal ran; left there, it would answer every later request with that old failure.
        if (shared.IsCompleted) loading.TryRemove(new KeyValuePair<string, Task<object>>(slot, shared));
        return shared;
    }

    // One place answers come from, with its own call budget, outage breaker and limit on calls in flight (the
    // budget limits how often calls start; with 20 s answers that alone would let them pile up).
    private sealed class Origin(int budget, TimeSpan period, CatalogBreaker breaker) : IDisposable
    {
        public RateWindow Window { get; } = new(budget, period);
        public CatalogBreaker Breaker { get; } = breaker;
        public SemaphoreSlim Flight { get; } = new(6, 6);
        public bool Down => !Breaker.Usable(DateTime.UtcNow);
        public bool Spare => Window.Free(DateTime.UtcNow) > budget / 2;
        public void Dispose() => Flight.Dispose();
    }

    // The prober's check takes one call from the same budget as everything else, and is skipped while it is spent.
    public bool ProbeBudget() => mono.Window.Reserve(DateTime.UtcNow, TimeSpan.Zero) is not null;

    public Task ProbeAsync(CancellationToken ct) => http.TextAsync(new Uri(Api ?? throw new ProviderException("The music API address is invalid."),
        "search/artists?q=daft%20punk&limit=1"), ct, limit: MonochromeProbe.ApiSlow + TimeSpan.FromSeconds(2));

    private Task<string> QueryAsync(Origin origin, string path)
        => QueryAsync(origin, new Uri(Api ?? throw new ProviderException("The music API address is invalid. Check it under Dashboard → Plugins → StreamHub."), path));

    // Deezer's charts, for browsing without a search: one call for songs, albums and artists, kept half an hour.
    public Task<MusicResults> PopularAsync(CancellationToken ct) => !Fallback
        ? Task.FromResult(new MusicResults([], [], []))
        : CachedAsync(deezer, "dz/chart", TimeSpan.FromMinutes(30), () => QueryAsync(deezer, new Uri(Deezer.Api, "chart/0?limit=50")), Deezer.ParseSearch, null, null, ct);

    // Deezer spreads what the catalog sends in one answer over several calls; they run together and are joined
    // into one JSON object, each part checked to be an object of its own first. query is appended to every path.
    private async Task<string> DeezerAsync(string query, params (string Name, string Path)[] parts)
    {
        var texts = await Task.WhenAll(parts.Select(p => QueryAsync(deezer, new Uri(Deezer.Api, p.Path + query))));
        return "{" + string.Join(",", parts.Zip(texts, (p, text) => JsonSerializer.Serialize(p.Name) + ":" + text)) + "}";
    }

    private async Task<string> QueryAsync(Origin origin, Uri uri)
    {
        if (origin.Down && !origin.Breaker.Due(DateTime.UtcNow)) throw new CatalogDownException();
        var wait = origin.Window.Reserve(DateTime.UtcNow, TimeSpan.FromSeconds(5)) ?? throw new RateLimitedException("The music catalog is busy. Please try again shortly.", null);
        if (wait > TimeSpan.Zero) await Task.Delay(wait);
        if (!await origin.Flight.WaitAsync(TimeSpan.FromSeconds(10))) throw new RateLimitedException("The music catalog is busy. Please try again shortly.", null);
        // Taken last, so the one check per period is only spent on a call that really goes out.
        if (!origin.Breaker.Allow(DateTime.UtcNow))
        {
            origin.Flight.Release();
            throw new CatalogDownException();
        }
        var started = DateTime.UtcNow;
        try
        {
            var text = await http.TextAsync(uri, CancellationToken.None, limit: CallLimit);
            if (origin == deezer) Deezer.Check(text);
            origin.Breaker.Success(DateTime.UtcNow, DateTime.UtcNow - started);
            return text;
        }
        catch (RateLimitedException)
        {
            origin.Window.Exhaust(DateTime.UtcNow, TimeSpan.FromSeconds(30));
            throw;
        }
        catch (SourceStatusException ex) when (ex.Status is 404 or 410) { throw new ProviderException("The music catalog no longer has this."); }
        catch (Exception ex) when (CatalogBreaker.IsOutage(ex, CancellationToken.None))
        {
            origin.Breaker.Failure(DateTime.UtcNow, CatalogBreaker.Cause(ex));
            throw new CatalogDownException();
        }
        finally { origin.Flight.Release(); }
    }

    // Text is plain; angle brackets are dropped so no client can mistake it for markup.
    private static string? Text(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
        && value.GetString()?.Replace("<", "", StringComparison.Ordinal).Replace(">", "", StringComparison.Ordinal).Trim() is { Length: > 0 } s ? s : null;
    private static int? Number(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= 0 ? n : null;
    private static string? Id(JsonElement e, params string[] keys) => keys.Select(key => Text(e, key)).FirstOrDefault(IsMonochrome);
    private static IEnumerable<JsonElement> Array(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    // Artwork is fetched by Jellyfin and by Subsonic clients, so it must stay on the catalog host. The address
    // is rebuilt from the checked parts: an empty "https://@host" passes as no user info but survives in AbsoluteUri.
    private static string? Artwork(JsonElement e, string key) => Text(e, key) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.IdnHost == ApiHost && uri.Query.Length == 0
        && Regex.IsMatch(uri.AbsolutePath, @"\A/proxy/[A-Za-z0-9/_.-]{1,200}\.(?:jpg|png|webp)\z", RegexOptions.None, TimeSpan.FromSeconds(1))
        ? "https://" + ApiHost + uri.AbsolutePath : null;

    // Search hits carry artistIds/artistNames; releases and artist pages nest artist objects.
    private static IReadOnlyList<MusicArtistRef> Artists(JsonElement e)
    {
        var nested = Array(e, "artists").Select(a => Id(a, "artistId", "id") is { } id && (Text(a, "name") ?? Text(a, "displayName")) is { } name
            ? new MusicArtistRef(id, name) : null).OfType<MusicArtistRef>();
        var ids = Array(e, "artistIds").Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null).ToArray();
        var names = Array(e, "artistNames").Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()?.Replace("<", "").Replace(">", "").Trim() : null).ToArray();
        var flat = ids.Zip(names).Where(p => IsMonochrome(p.First) && !string.IsNullOrEmpty(p.Second)).Select(p => new MusicArtistRef(p.First!, p.Second!));
        return nested.Concat(flat).DistinctBy(a => a.Id).Take(20).ToArray();
    }

    // Inside a release the release's own ID wins: a track is later looked up in the release its ID names.
    public static MusicTrack? ParseTrack(JsonElement e, string? releaseId = null)
    {
        if (Id(e, "trackId", "id") is not { } id || Text(e, "title") is not { } title) return null;
        if (e.TryGetProperty("playable", out var playable) && playable.ValueKind == JsonValueKind.False) return null;
        if ((IsMonochrome(releaseId) ? releaseId : Id(e, "releaseId")) is not { } release) return null;
        var isrc = Text(e, "isrc") is { } code && Regex.IsMatch(code, @"\A[A-Z0-9]{12}\z", RegexOptions.None, TimeSpan.FromSeconds(1)) ? code : null;
        return new MusicTrack(id, title, Artists(e), release, Artwork(e, "artwork"), Number(e, "duration"), isrc,
            e.TryGetProperty("explicit", out var explicitFlag) && explicitFlag.ValueKind == JsonValueKind.True,
            Number(e, "discNumber") is int disc and > 0 and < 100 ? disc : null, Number(e, "trackNumber") is int number and > 0 and < 1000 ? number : null);
    }

    public static MusicRelease? ParseReleaseNode(JsonElement e)
    {
        if (Id(e, "releaseId", "id") is not { } id || Text(e, "title") is not { } title) return null;
        var date = DateTime.TryParse(Text(e, "releaseDate"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            && parsed.Year is > 1800 and < 2200 ? parsed : (DateTime?)null;
        var type = Text(e, "releaseType")?.ToUpperInvariant() is "ALBUM" or "SINGLE" or "EP" or "COMPILATION" ? Text(e, "releaseType")!.ToUpperInvariant() : "ALBUM";
        var tracks = Array(e, "tracks").Select(t => ParseTrack(t, id)).OfType<MusicTrack>().DistinctBy(t => t.Id).Take(500)
            .OrderBy(t => t.Disc ?? 1).ThenBy(t => t.Number ?? int.MaxValue).ToArray();
        return new MusicRelease(id, title, Artists(e), type, date, Text(e, "label"), Artwork(e, "artwork"), Number(e, "trackCount"), tracks);
    }

    private static MusicArtistPage? ParseArtistNode(JsonElement e)
    {
        if (Id(e, "artistId", "id") is not { } id || (Text(e, "name") ?? Text(e, "displayName")) is not { } name) return null;
        // "releases" mixes every type; the typed lists can hold releases it left out.
        var releases = new[] { "albums", "releases", "singles", "compilations" }.SelectMany(key => Array(e, key)).Select(ParseReleaseNode).OfType<MusicRelease>()
            .DistinctBy(r => r.Id).Take(200).ToArray();
        var top = Array(e, "topTracks").Select(t => ParseTrack(t)).OfType<MusicTrack>().DistinctBy(t => t.Id).Take(50).ToArray();
        return new MusicArtistPage(id, name, Artwork(e, "avatar"), Text(e, "bio") ?? Text(e, "biography") ?? "", top, releases);
    }

    private static JsonElement Root(JsonDocument document) => document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement
        : throw new ProviderException("The music catalog returned an unexpected response.");

    public static MusicResults ParseSearch(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = Root(document);
        return new MusicResults(Array(root, "tracks").Select(t => ParseTrack(t)).OfType<MusicTrack>().DistinctBy(t => t.Id).Take(50).ToArray(),
            Array(root, "releases").Select(ParseReleaseNode).OfType<MusicRelease>().DistinctBy(r => r.Id).Take(50).ToArray(),
            Array(root, "artists").Select(ParseArtistNode).OfType<MusicArtistPage>().DistinctBy(a => a.Id).Take(50).ToArray());
    }

    public static MusicRelease ParseRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ParseReleaseNode(Root(document)) ?? throw new ProviderException("This album is unavailable.");
    }

    public static MusicArtistPage ParseArtist(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ParseArtistNode(Root(document)) ?? throw new ProviderException("This artist is unavailable.");
    }

    public void Dispose()
    {
        cache.Dispose();
        tracks.Dispose();
        twins.Dispose();
        mono.Dispose();
        deezer.Dispose();
        refreshes.Dispose();
    }
}
