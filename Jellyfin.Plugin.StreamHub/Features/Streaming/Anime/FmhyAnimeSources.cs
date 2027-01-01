using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// AniZone direct HTML/HLS anime source (FMHY Anime Streaming).
/// </summary>
public sealed class AniZoneSource(SafeHttp http) : IAnimeSource
{
    public static readonly Uri Origin = new("https://anizone.to/");
    private static readonly Regex SeriesLinkRx = new(@"href\s*=\s*[""'](?:https://anizone\.to)?/anime/([a-z0-9-]+)[""'][^>]*>([^<]{1,120})<", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex EpisodeLinkRx = new(@"href\s*=\s*[""'](?:https://anizone\.to)?/anime/([a-z0-9-]+)/(\d+(?:\.\d+)?)[""']", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    public string Id => "anizone";
    public string Name => StreamingProviderCatalog.Label(Id);

    public static IReadOnlyList<SourceTitle> ParseSearchHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<SourceTitle>();
        foreach (Match m in SeriesLinkRx.Matches(html))
        {
            var slug = m.Groups[1].Value.Trim();
            var title = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
            if (slug.Length == 0 || title.Length == 0 || !seen.Add(slug)) continue;
            found.Add(new SourceTitle(slug, title));
        }

        return found;
    }

    public static IReadOnlyList<SourceEpisode> ParseEpisodesHtml(string html, string seriesId)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];
        var found = new List<SourceEpisode>();
        var seen = new HashSet<decimal>();
        foreach (Match m in EpisodeLinkRx.Matches(html))
        {
            if (!string.Equals(m.Groups[1].Value, seriesId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!decimal.TryParse(m.Groups[2].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var num)) continue;
            if (!seen.Add(num)) continue;
            found.Add(new SourceEpisode($"{seriesId}/{m.Groups[2].Value}", num, $"Episode {m.Groups[2].Value}"));
        }

        return found.OrderBy(e => e.Number).ToArray();
    }

    public async Task<IReadOnlyList<SourceTitle>> SearchAsync(string title, CancellationToken ct)
    {
        var html = await http.TextAsync(new Uri(Origin, $"anime?search={Uri.EscapeDataString(title)}"), ct, open: true).ConfigureAwait(false);
        return ParseSearchHtml(html);
    }

    public async Task<IReadOnlyList<SourceEpisode>> EpisodesAsync(string seriesId, Anime anime, CancellationToken ct)
    {
        var html = await http.TextAsync(new Uri(Origin, $"anime/{Uri.EscapeDataString(seriesId)}"), ct, open: true).ConfigureAwait(false);
        return ParseEpisodesHtml(html, seriesId);
    }

    public async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(string episodeId, CancellationToken ct)
    {
        var html = await http.TextAsync(new Uri(Origin, $"anime/{episodeId}"), ct, open: true).ConfigureAwait(false);
        var stream = StreamingParsingHelpers.ExtractFirstHlsUri(html) ?? throw new ProviderException("No playable HLS stream found on AniZone.");
        var headers = new Dictionary<string, string> { ["Referer"] = Origin.ToString() };
        return AnimeSourceHelpers.FilterAndDeduplicate([new ResolvedVideo(stream, "HLS", headers, false, Hls: true)]);
    }
}

/// <summary>
/// AllAnime / AllManga GraphQL anime source (FMHY Anime Streaming; VPN required due to CF edge filtering).
/// </summary>
public sealed class AllAnimeSource(SafeHttp http) : IAnimeSource
{
    public static readonly Uri ApiEndpoint = new("https://api.allanime.day/api");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string>
    {
        ["Referer"] = "https://allmanga.to/",
        ["Origin"] = "https://allmanga.to"
    };

    public string Id => "allanime";
    public string Name => StreamingProviderCatalog.Label(Id);

    public static IReadOnlyList<SourceTitle> ParseSearchJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("shows", out var shows)
            || !shows.TryGetProperty("edges", out var edges)
            || edges.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<SourceTitle>();
        foreach (var edge in edges.EnumerateArray())
        {
            var id = StreamingParsingHelpers.JsonString(edge, "_id");
            var name = StreamingParsingHelpers.JsonString(edge, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
            results.Add(new SourceTitle(id, name));
        }

        return results;
    }

    public static IReadOnlyList<SourceEpisode> ParseEpisodesJson(string json, string seriesId)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("show", out var show)
            || !show.TryGetProperty("availableEpisodesDetail", out var detail)
            || !detail.TryGetProperty("sub", out var sub)
            || sub.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<SourceEpisode>();
        foreach (var el in sub.EnumerateArray())
        {
            var epStr = el.GetString();
            if (string.IsNullOrWhiteSpace(epStr)) continue;
            if (!decimal.TryParse(epStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var num)) continue;
            list.Add(new SourceEpisode($"{seriesId}:{epStr}", num, $"Episode {epStr}"));
        }

        return list.OrderBy(e => e.Number).ToArray();
    }

    public static string DecodeAllAnimeUrl(string raw)
    {
        if (!raw.StartsWith("--", StringComparison.Ordinal))
        {
            return raw;
        }

        var hex = raw[2..];
        var chars = new List<char>(hex.Length / 2);
        for (var i = 0; i + 1 < hex.Length; i += 2)
        {
            if (byte.TryParse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                chars.Add((char)(b ^ 0x38));
            }
        }

        return new string(chars.ToArray());
    }

    public async Task<IReadOnlyList<SourceTitle>> SearchAsync(string title, CancellationToken ct)
    {
        var query = "query($search:SearchInput $limit:Int $page:Int $translationType:VaildTranslationTypeEnum $countryOrigin:VaildCountryOriginEnum){shows(search:$search limit:$limit page:$page translationType:$translationType countryOrigin:$countryOrigin){edges{_id name}}}";
        var payload = JsonSerializer.Serialize(new
        {
            variables = new { search = new { allowAdult = false, allowUnknown = false, query = title }, limit = 10, page = 1, translationType = "sub", countryOrigin = "ALL" },
            query
        });
        var json = await http.TextAsync(ApiEndpoint, ct, json: payload, headers: Headers, open: true).ConfigureAwait(false);
        return ParseSearchJson(json);
    }

    public async Task<IReadOnlyList<SourceEpisode>> EpisodesAsync(string seriesId, Anime anime, CancellationToken ct)
    {
        var query = "query($showId:String!){show(_id:$showId){availableEpisodesDetail}}";
        var payload = JsonSerializer.Serialize(new { variables = new { showId = seriesId }, query });
        var json = await http.TextAsync(ApiEndpoint, ct, json: payload, headers: Headers, open: true).ConfigureAwait(false);
        return ParseEpisodesJson(json, seriesId);
    }

    public Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(string episodeId, CancellationToken ct)
        => ResolveByTranslationAsync(episodeId, "sub", ct);

    public Task<IReadOnlyList<ResolvedVideo>> ResolveDubAsync(string episodeId, CancellationToken ct)
        => ResolveByTranslationAsync(episodeId, "dub", ct);

    private async Task<IReadOnlyList<ResolvedVideo>> ResolveByTranslationAsync(string episodeId, string translationType, CancellationToken ct)
    {
        var sep = episodeId.IndexOf(':');
        if (sep <= 0) throw new ProviderException("Invalid AllAnime episode identifier.");
        var (showId, epStr) = (episodeId[..sep], episodeId[(sep + 1)..]);

        var query = "query($showId:String! $translationType:VaildTranslationTypeEnum! $episodeString:String!){episode(showId:$showId translationType:$translationType episodeString:$episodeString){sourceUrls}}";
        var payload = JsonSerializer.Serialize(new
        {
            variables = new { showId, translationType, episodeString = epStr },
            query
        });
        var json = await http.TextAsync(ApiEndpoint, ct, json: payload, headers: Headers, open: true).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("episode", out var ep)
            || !ep.TryGetProperty("sourceUrls", out var urls)
            || urls.ValueKind != JsonValueKind.Array)
        {
            throw new ProviderException("No playable sources returned by AllAnime.");
        }

        var videos = new List<ResolvedVideo>();
        foreach (var entry in urls.EnumerateArray())
        {
            var raw = StreamingParsingHelpers.JsonString(entry, "sourceUrl");
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var decoded = DecodeAllAnimeUrl(raw);
            if (StreamingParsingHelpers.TryHttpsUri(decoded) is not { } uri) continue;
            if (!uri.AbsolutePath.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
                && !uri.AbsolutePath.Contains(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
            var isHls = uri.AbsolutePath.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
            videos.Add(new ResolvedVideo(uri, isHls ? "HLS" : "MP4", Headers, false, Hls: isHls));
        }

        var unique = AnimeSourceHelpers.FilterAndDeduplicate(videos);
        if (unique.Count == 0)
        {
            throw new ProviderException("AllAnime returned no direct HTTPS HLS/MP4 streams.");
        }

        return unique;
    }
}
