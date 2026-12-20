using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

// vidly.pro, keyed by TMDB id: preload link carries HLS stream, separate endpoint serves English subtitles.
public sealed class VidlySource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    public static readonly Uri Origin = new("https://vidly.pro/");
    private static readonly Regex PreloadTag = new(@"<link\b[^>]*\bpreload\b[^>]*>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Href = new(@"\bhref\s*=\s*""(https://[^""]+)""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    public override string Id => "vidly";

    public static string Path(Film film, int? season, int? episode) => StreamingParsingHelpers.BuildTmdbPath(film, season, episode);

    public static Uri? StreamFrom(string html) => PreloadTag.Matches(html).Select(tag => Href.Match(tag.Value))
        .Where(m => m.Success).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))
        .Where(link => link.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
        .Select(link => StreamingParsingHelpers.TryHttpsUri(link)).FirstOrDefault(uri => uri is not null);

    public static IReadOnlyList<Subtitle> SubtitlesFrom(string json) => StreamingParsingHelpers.ParseVidlySubtitles(json);

    public static Task<IReadOnlyList<Subtitle>> SubtitlesAsync(SafeHttp http, Film film, int? season, int? episode, CancellationToken ct) =>
        StreamingParsingHelpers.FetchFallbackSubtitlesAsync(http, film, season, episode, ct);

    public static Task EnsurePlaylistAsync(SafeHttp http, Uri stream, IReadOnlyDictionary<string, string> headers, CancellationToken ct) =>
        StreamingParsingHelpers.EnsureHlsPlaylistAsync(http, stream, headers, ct);

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var html = await Http.TextAsync(new Uri(Origin, Path(film, season, episode)), ct, open: true).ConfigureAwait(false);
        if (StreamFrom(html) is not { } stream)
        {
            throw new ProviderException(film.Kind == FilmKind.Movie ? "not listed" : $"season {season} episode {episode} is not listed");
        }

        var headers = new Dictionary<string, string> { ["Referer"] = Origin.ToString(), ["Origin"] = Origin.GetLeftPart(UriPartial.Authority) };
        return await VerifyAndBuildAsync(stream, "HLS", headers, film, season, episode, null, ct, fetchFallbackSubtitles: true).ConfigureAwait(false);
    }
}

// Astra, the player behind fprime.at: AES-256-GCM encrypted HLS address ("as_" prefix).
public sealed class AstraSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    private static readonly Uri Api = new("https://serverone.insidethisplaceiswarm.cc/astra");
    private static readonly byte[] Key = Convert.FromHexString("cc668a8304b57864709efdfc0051a619e146c0c8b486f190a06d1c1cf96af698");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string> { ["Referer"] = "https://fprime.at/", ["Origin"] = "https://fprime.at" };

    public override string Id => "astra";

    public static string Query(Film film, int? season, int? episode) => film.Kind == FilmKind.Movie
        ? $"?tmdbId={film.Id.ToString(CultureInfo.InvariantCulture)}&type=movie"
        : $"?tmdbId={film.Id.ToString(CultureInfo.InvariantCulture)}&type=tv&seasonId={season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}&episodeId={episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}";

    public static Uri? Decrypt(string sealedUrl, byte[]? key = null)
    {
        if (!sealedUrl.StartsWith("as_", StringComparison.Ordinal)) return null;
        byte[] data;
        try { data = Convert.FromHexString(sealedUrl[3..]); }
        catch (FormatException) { return null; }
        if (data.Length <= 28) return null;
        var plain = new byte[data.Length - 28];
        try
        {
            using var aes = new AesGcm(key ?? Key, 16);
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(12, data.Length - 28), data.AsSpan(data.Length - 16), plain);
        }
        catch (CryptographicException) { return null; }
        return StreamingParsingHelpers.TryHttpsUri(Encoding.UTF8.GetString(plain));
    }

    public static string? SealedFrom(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Object) return null;
        foreach (var source in sources.EnumerateObject())
        {
            if (StreamingParsingHelpers.JsonString(source.Value, "url") is { } url) return url;
        }

        return null;
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var json = await Http.TextAsync(new Uri(Api + Query(film, season, episode)), ct, open: true).ConfigureAwait(false);
        if (SealedFrom(json) is not { } sealedUrl) throw new ProviderException("not listed");
        var stream = Decrypt(sealedUrl) ?? throw new ProviderException("the stream address could not be read");
        return await VerifyAndBuildAsync(stream, "HLS", Headers, film, season, episode, null, ct, fetchFallbackSubtitles: true).ConfigureAwait(false);
    }
}

// vidbolt.xyz, asked for H.264 only (hevc=0).
public sealed class VidBoltSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    private static readonly Uri Origin = new("https://vidbolt.xyz/");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string> { ["Referer"] = "https://vidbolt.xyz/", ["Origin"] = "https://vidbolt.xyz" };

    public override string Id => "vidbolt";

    public static string Query(Film film, int? season, int? episode) => film.Kind == FilmKind.Movie
        ? $"api/resolve?type=movie&id={film.Id.ToString(CultureInfo.InvariantCulture)}&hevc=0"
        : $"api/resolve?type=tv&id={film.Id.ToString(CultureInfo.InvariantCulture)}&season={season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}&episode={episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}&hevc=0";

    public static Uri? StreamFrom(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("stream", out var stream) || stream.ValueKind != JsonValueKind.Object
            || !stream.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array) return null;
        foreach (var source in sources.EnumerateArray())
        {
            if (StreamingParsingHelpers.JsonString(source, "kind") is { } kind && kind != "hls") continue;
            if (StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(source, "url")) is { } link
                && !link.AbsoluteUri.Contains("preview", StringComparison.OrdinalIgnoreCase)) return link;
        }

        return null;
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var json = await Http.TextAsync(new Uri(Origin, Query(film, season, episode)), ct, headers: Headers, open: true).ConfigureAwait(false);
        var stream = StreamFrom(json) ?? throw new ProviderException("not listed");
        return await VerifyAndBuildAsync(stream, "HLS", Headers, film, season, episode, null, ct, fetchFallbackSubtitles: true).ConfigureAwait(false);
    }
}

// punkflix.net, behind Cinezo and ArrowTV.
public sealed class PunkflixSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    private static readonly Uri Origin = new("https://punkflix.net/");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string> { ["Referer"] = "https://player.cinezo.live/", ["Origin"] = "https://player.cinezo.live" };

    public override string Id => "punkflix";

    public static string Path(Film film, int? season, int? episode) => StreamingParsingHelpers.BuildTmdbPath(film, season, episode) + ".json";

    public static (Uri? Stream, IReadOnlyList<Subtitle> Subtitles) Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Uri? stream = null;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("stream", out var links))
        {
            stream = StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(links, "hls"));
        }

        var subtitles = new List<Subtitle>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("subtitles", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (StreamingParsingHelpers.JsonString(item, "language") is not ("eng" or "en")) continue;
                if (StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(item, "url")) is not { } track) continue;
                subtitles.Add(new Subtitle(StreamingParsingHelpers.JsonString(item, "title") ?? "English", "en", track));
            }
        }

        return (stream, Languages.Arrange(subtitles));
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var (stream, subtitles) = Parse(await Http.TextAsync(new Uri(Origin, Path(film, season, episode)), ct, headers: Headers, open: true).ConfigureAwait(false));
        if (stream is null) throw new ProviderException("not listed");
        return await VerifyAndBuildAsync(stream, "HLS", Headers, film, season, episode, subtitles, ct).ConfigureAwait(false);
    }
}

// VidRift, behind 7Movies and Ghostflix.
public sealed class VidRiftSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    private static readonly Uri Token = new("https://7movies.ac/api/playback-token");
    private static readonly Uri Player = new("https://embed.vidrift.net/");
    private static readonly IReadOnlyDictionary<string, string> Boot = new Dictionary<string, string> { ["Referer"] = "https://embed.vidrift.net/embed2/play", ["x-embed-parent"] = "https://7movies.ac" };
    private static readonly IReadOnlyDictionary<string, string> Orion = new Dictionary<string, string> { ["Referer"] = "https://embed.vidrift.net/" };
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    public override string Id => "vidrift";

    public static string TokenBody(Film film, int? season, int? episode) => film.Kind == FilmKind.Movie
        ? $"{{\"tmdbId\":{film.Id.ToString(CultureInfo.InvariantCulture)},\"type\":\"movie\"}}"
        : $"{{\"tmdbId\":{film.Id.ToString(CultureInfo.InvariantCulture)},\"type\":\"tv\",\"season\":{season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)},\"episode\":{episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}}}";

    public static string BootPath(Film film, int? season, int? episode, string? token)
    {
        var id = film.Id.ToString(CultureInfo.InvariantCulture);
        var (s, e) = (season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture), episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture));
        var path = film.Kind == FilmKind.Movie ? $"api/boot/movie/{id}?type=movie&id={id}" : $"api/boot/tv/{id}/{s}/{e}?type=tv&id={id}&season={s}&episode={e}";
        return path + "&source=0&provider=&shell=1" + (token is { Length: > 0 } ? "&token=" + Uri.EscapeDataString(token) : "");
    }

    public static string? ParseToken(string json)
    {
        using var document = JsonDocument.Parse(json);
        return StreamingParsingHelpers.JsonString(document.RootElement, "token") is { Length: > 0 and < 4096 } value ? value : null;
    }

    public static (Uri Stream, IReadOnlyDictionary<string, string> Headers, string Quality, IReadOnlyList<Subtitle> Subtitles)? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object) return null;
        var subtitles = new List<Subtitle>();
        if (meta.TryGetProperty("bigbangSubtitles", out var bigbangSubs) && bigbangSubs.ValueKind == JsonValueKind.Array)
            foreach (var sub in bigbangSubs.EnumerateArray())
                if (StreamingParsingHelpers.JsonString(sub, "lang") == "en" && StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(sub, "url")) is { } url)
                    subtitles.Add(new Subtitle(StreamingParsingHelpers.JsonString(sub, "label") ?? "English", "en", url));
        if (root.TryGetProperty("shell", out var shell) && shell.ValueKind == JsonValueKind.Object && shell.TryGetProperty("subtitles", out var shellSubs) && shellSubs.ValueKind == JsonValueKind.Array)
            foreach (var sub in shellSubs.EnumerateArray())
                if (StreamingParsingHelpers.JsonString(sub, "lang") == "en" && StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(sub, "url"), Player) is { } url && url.Host == Player.Host)
                    subtitles.Add(new Subtitle(StreamingParsingHelpers.JsonString(sub, "label") ?? "English", "en", url));
        var tracks = Languages.Arrange(subtitles.Take(4));
        if (StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(meta, "bigbangUrl")) is { } bigbang)
            return (bigbang, None, StreamingParsingHelpers.JsonString(meta, "bigbangCodec") is "hevc" ? "HLS HEVC" : "HLS H.264", tracks);
        if ((StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(meta, "vexonUrl")) ?? StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(meta, "evionUrl"))) is { } wide)
            return (wide, None, "HLS 1080p H.264", tracks);
        if (meta.TryGetProperty("orionStreams", out var orion) && orion.ValueKind == JsonValueKind.Array)
            foreach (var stream in orion.EnumerateArray())
                if (StreamingParsingHelpers.JsonString(stream, "name")?.Contains("Original", StringComparison.OrdinalIgnoreCase) == true
                    && StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(stream, "url"), Player) is { } url && url.Host == Player.Host)
                    return (url, Orion, "HLS HEVC", tracks);
        return null;
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        string? token = null;
        try
        {
            var tokenJson = await Http.TextAsync(Token, ct, json: TokenBody(film, season, episode),
                headers: new Dictionary<string, string> { ["Origin"] = "https://7movies.ac" }, open: true, limit: TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            token = ParseToken(tokenJson);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { }

        var found = Parse(await Http.TextAsync(new Uri(Player, BootPath(film, season, episode, token)), ct, headers: Boot, open: true).ConfigureAwait(false))
            ?? throw new ProviderException("not listed");
        return await VerifyAndBuildAsync(found.Stream, found.Quality, found.Headers, film, season, episode, found.Subtitles, ct).ConfigureAwait(false);
    }
}

// Rive (rivestream / CorsFlix).
public sealed class RiveSource(SafeHttp http, Func<DateTimeOffset>? clock = null) : TmdbFilmSourceBase(http)
{
    private static readonly Uri Api = new("https://www.rivestream.app/api/backendfetch");
    private static readonly IReadOnlyDictionary<string, string> Site = new Dictionary<string, string> { ["Referer"] = "https://www.rivestream.app/" };
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();
    private static readonly string[] Table = ["4Z7lUo", "gwIVSMD", "PLmz2elE2v", "Z4OFV0", "SZ6RZq6Zc", "zhJEFYxrz8", "FOm7b0", "axHS3q4KDq", "o9zuXQ", "4Aebt", "wgjjWwKKx", "rY4VIxqSN", "kfjbnSo", "2DyrFA1M", "YUixDM9B", "JQvgEj0", "mcuFx6JIek", "eoTKe26gL", "qaI9EVO1rB", "0xl33btZL", "1fszuAU", "a7jnHzst6P", "wQuJkX", "cBNhTJlEOf", "KNcFWhDvgT", "XipDGjST", "PCZJlbHoyt", "2AYnMZkqd", "HIpJh", "KH0C3iztrG", "W81hjts92", "rJhAT", "NON7LKoMQ", "NMdY3nsKzI", "t4En5v", "Qq5cOQ9H", "Y9nwrp", "VX5FYVfsf", "cE5SJG", "x1vj1", "HegbLe", "zJ3nmt4OA", "gt7rxW57dq", "clIE9b", "jyJ9g", "B5jXjMCSx", "cOzZBZTV", "FTXGy", "Dfh1q1", "ny9jqZ2POI", "X2NnMn", "MBtoyD", "qz4Ilys7wB", "68lbOMye", "3YUJnmxp", "1fv5Imona", "PlfvvXD7mA", "ZarKfHCaPR", "owORnX", "dQP1YU", "dVdkx", "qgiK0E", "cx9wQ", "5F9bGa", "7UjkKrp", "Yvhrj", "wYXez5Dg3", "pG4GMU", "MwMAu", "rFRD5wlM"];

    public override string Id => "rive";

    public static string Key(int id)
    {
        var text = id.ToString(CultureInfo.InvariantCulture);
        var cut = id % text.Length / 2;
        return Convert.ToBase64String(Encoding.ASCII.GetBytes(Outer(Inner(text[..cut] + Table[id % Table.Length] + text[cut..]))));
    }

    private static string JsHex(uint value)
    {
        var signed = unchecked((int)value);
        var hex = signed < 0 ? "-" + ((uint)-(long)signed).ToString("x", CultureInfo.InvariantCulture) : value.ToString("x", CultureInfo.InvariantCulture);
        return hex.PadLeft(8, '0');
    }

    private static uint Mul(uint n, uint k) => unchecked((n & 0xffff) * k + ((((n >> 16) * k) & 0xffff) << 16));
    private static uint MulWide(uint n, uint k) => unchecked((n & 0xffff) * k + (((n >> 16) * k) << 16));
    private static uint Rotl(uint n, int k) => k == 0 ? n : (n << k) | (n >> (32 - k));

    private static string Inner(string s)
    {
        uint t = 0;
        for (var n = 0; n < s.Length; n++)
        {
            uint r = s[n];
            t = unchecked(r + (t << 6) + (t << 16) - t);
            var i = Rotl(t, n % 5);
            var j = n % 7;
            t ^= i ^ unchecked((r << j) | (r >> (8 - j)));
            t = unchecked(t + ((t >> 11) ^ (t << 3)));
        }
        t ^= t >> 15; t = Mul(t, 49842); t ^= t >> 13; t = Mul(t, 40503); t ^= t >> 16;
        return JsHex(t);
    }

    private static string Outer(string s)
    {
        var n = 3735928559u ^ (uint)s.Length;
        for (var e = 0; e < s.Length; e++)
        {
            uint r = s[e];
            r ^= (uint)((131 * e + 89) ^ (int)(r << (e % 5))) & 255;
            n = Rotl(n, 7) ^ r;
            n = MulWide(n, 60205);
            n ^= n >> 11;
        }
        n ^= n >> 15; n = MulWide(n, 49842); n ^= n >> 13; n = MulWide(n, 40503); n ^= n >> 16; n = MulWide(n, 10196); n ^= n >> 15;
        return JsHex(n);
    }

    public static string Query(Film film, int? season, int? episode, string service, DateTimeOffset now)
    {
        var id = film.Id.ToString(CultureInfo.InvariantCulture);
        var what = film.Kind == FilmKind.Movie ? $"requestID=movieVideoProvider&id={id}"
            : $"requestID=tvVideoProvider&id={id}&season={season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}&episode={episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}";
        return $"?{what}&service={service}&cb={(now.ToUnixTimeMilliseconds() / 3_000_000).ToString(CultureInfo.InvariantCulture)}&secretKey={Uri.EscapeDataString(Key(film.Id))}&proxyMode=noProxy";
    }

    public static (Uri Stream, string Quality, IReadOnlyList<Subtitle> Subtitles)? Parse(string json, bool englishOnly)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        var streams = new List<(Uri Url, string Quality)>();
        if (data.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
            foreach (var source in sources.EnumerateArray())
            {
                var quality = StreamingParsingHelpers.JsonString(source, "quality") ?? "";
                if (StreamingParsingHelpers.JsonString(source, "format") is { } format && format != "hls") continue;
                if (englishOnly && !quality.Contains("English", StringComparison.OrdinalIgnoreCase)) continue;
                if (StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(source, "url")) is { } url) streams.Add((url, quality));
            }
        if (streams.Count == 0) return null;
        var best = streams.OrderByDescending(s => FilmSources.LabelHeight(s.Quality)).First();
        var subtitles = new List<Subtitle>();
        if (data.TryGetProperty("captions", out var captions) && captions.ValueKind == JsonValueKind.Array)
            foreach (var caption in captions.EnumerateArray())
                if (StreamingParsingHelpers.JsonString(caption, "language")?.StartsWith("English", StringComparison.OrdinalIgnoreCase) == true
                    && StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(caption, "file")) is { } file)
                    subtitles.Add(new Subtitle("English", "en", file));
        return (best.Url, FilmSources.LabelHeight(best.Quality) is > 0 and var h ? h.ToString(CultureInfo.InvariantCulture) + "p" : "HLS", Languages.Arrange(subtitles.DistinctBy(s => s.Url).Take(3)));
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var now = clock?.Invoke() ?? DateTimeOffset.UtcNow;
        foreach (var (service, headers, englishOnly) in new[] { ("citadel", None, true), ("primevids", Site, false) })
        {
            string json;
            try { json = await Http.TextAsync(new Uri(Api + Query(film, season, episode, service, now)), ct, open: true, limit: TimeSpan.FromSeconds(15)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is SourceStatusException or TaskCanceledException && !ct.IsCancellationRequested) { continue; }
            if (Parse(json, englishOnly) is not { } found) continue;
            try { return await VerifyAndBuildAsync(found.Stream, found.Quality, headers, film, season, episode, found.Subtitles, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is ProviderException or SourceStatusException) { continue; }
        }

        throw new ProviderException("not listed");
    }
}
