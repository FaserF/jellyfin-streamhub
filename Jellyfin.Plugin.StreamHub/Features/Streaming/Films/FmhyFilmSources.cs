using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// VixSrc / StreamingUnity TMDB-keyed HLS provider (FMHY Dedicated-Server).
/// </summary>
public sealed class VixSrcSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    public static readonly Uri Origin = new("https://vixsrc.to/");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string>
    {
        ["Referer"] = "https://vixsrc.to/",
        ["Origin"] = "https://vixsrc.to"
    };

    private static readonly Regex MasterUrlRx = new(@"url\s*:\s*['""](https://[^'""]+)['""]", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex TokenRx = new(@"['""]?token['""]?\s*:\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex ExpiresRx = new(@"['""]?expires['""]?\s*:\s*['""]?(\d+)['""]?", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    public override string Id => "vixsrc";

    public static string Path(Film film, int? season, int? episode) => StreamingParsingHelpers.BuildTmdbPath(film, season, episode);

    public static Uri? ParsePlaylistUrl(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var masterIdx = html.IndexOf("masterPlaylist", StringComparison.OrdinalIgnoreCase);
        var scope = masterIdx >= 0 ? html[masterIdx..Math.Min(html.Length, masterIdx + 1000)] : html;
        var urlMatch = MasterUrlRx.Match(scope);
        if (urlMatch.Success)
        {
            var baseUrl = WebUtility.HtmlDecode(urlMatch.Groups[1].Value);
            var tokenMatch = TokenRx.Match(scope);
            var expMatch = ExpiresRx.Match(scope);
            if (tokenMatch.Success)
            {
                var sep = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
                var built = $"{baseUrl}{sep}token={Uri.EscapeDataString(tokenMatch.Groups[1].Value)}";
                if (expMatch.Success)
                {
                    built += $"&expires={Uri.EscapeDataString(expMatch.Groups[1].Value)}";
                }

                built += "&h=1";
                return StreamingParsingHelpers.TryHttpsUri(built);
            }

            return StreamingParsingHelpers.TryHttpsUri(baseUrl);
        }

        return StreamingParsingHelpers.ExtractFirstHlsUri(html);
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var html = await Http.TextAsync(new Uri(Origin, Path(film, season, episode)), ct, headers: Headers, open: true).ConfigureAwait(false);
        var stream = ParsePlaylistUrl(html) ?? throw new ProviderException("not listed");
        return await VerifyAndBuildAsync(stream, "HLS 1080p", Headers, film, season, episode, null, ct, fetchFallbackSubtitles: true).ConfigureAwait(false);
    }
}

/// <summary>
/// VidSrc embed-to-HLS resolver (FMHY Streaming APIs).
/// </summary>
public sealed class VidSrcEmbedSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    public static readonly Uri Origin = new("https://vidsrc-embed.ru/");
    private static readonly Regex IframeRx = new(@"<iframe[^>]+src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex FileHlsRx = new(@"file\s*:\s*[""'](https://[^""']+\.m3u8[^""']*)[""']", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    public override string Id => "vidsrc";

    public static string EmbedPath(Film film, int? season, int? episode) =>
        film.Kind == FilmKind.Movie
            ? $"embed/movie?tmdb={film.Id}"
            : $"embed/tv?tmdb={film.Id}&season={season.GetValueOrDefault(1)}&episode={episode.GetValueOrDefault(1)}";

    public static Uri? ExtractIframeUri(string html, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var match = IframeRx.Match(html);
        if (!match.Success)
        {
            return null;
        }

        var raw = WebUtility.HtmlDecode(match.Groups[1].Value.Trim());
        if (raw.StartsWith("//", StringComparison.Ordinal))
        {
            raw = "https:" + raw;
        }

        return StreamingParsingHelpers.TryHttpsUri(raw, baseUri);
    }

    public static Uri? ExtractHlsFromPlayer(string html)
    {
        var match = FileHlsRx.Match(html);
        if (match.Success)
        {
            return StreamingParsingHelpers.TryHttpsUri(WebUtility.HtmlDecode(match.Groups[1].Value));
        }

        return StreamingParsingHelpers.ExtractFirstHlsUri(html);
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var currentUri = new Uri(Origin, EmbedPath(film, season, episode));
        var referer = Origin.ToString();

        for (var depth = 0; depth < 3; depth++)
        {
            var headers = new Dictionary<string, string> { ["Referer"] = referer };
            var html = await Http.TextAsync(currentUri, ct, headers: headers, open: true).ConfigureAwait(false);
            if (ExtractHlsFromPlayer(html) is { } hls)
            {
                var streamHeaders = new Dictionary<string, string>
                {
                    ["Referer"] = currentUri.ToString(),
                    ["Origin"] = currentUri.GetLeftPart(UriPartial.Authority)
                };
                return await VerifyAndBuildAsync(hls, "HLS", streamHeaders, film, season, episode, null, ct, fetchFallbackSubtitles: true).ConfigureAwait(false);
            }

            if (ExtractIframeUri(html, currentUri) is not { } next)
            {
                break;
            }

            referer = currentUri.ToString();
            currentUri = next;
        }

        throw new ProviderException("not listed");
    }
}

/// <summary>
/// VidLink Pro TMDB-keyed HLS provider (FMHY Streaming APIs).
/// </summary>
public sealed class VidLinkSource(SafeHttp http) : TmdbFilmSourceBase(http)
{
    public static readonly Uri Origin = new("https://vidlink.pro/");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string>
    {
        ["Referer"] = "https://vidlink.pro/",
        ["Origin"] = "https://vidlink.pro"
    };

    public override string Id => "vidlink";

    public static string Path(Film film, int? season, int? episode) => StreamingParsingHelpers.BuildTmdbPath(film, season, episode);

    public static (Uri? Stream, IReadOnlyList<Subtitle> Subtitles) ParsePayload(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return (null, []);
        }

        if (content.TrimStart().StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                Uri? stream = null;
                if (root.TryGetProperty("stream", out var streamObj))
                {
                    stream = StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(streamObj, "playlist"))
                        ?? StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(streamObj, "url"));
                }

                stream ??= StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(root, "url"));
                var subs = new List<Subtitle>();
                if (root.TryGetProperty("captions", out var caps) && caps.ValueKind == JsonValueKind.Array)
                {
                    foreach (var cap in caps.EnumerateArray())
                    {
                        var lang = StreamingParsingHelpers.JsonString(cap, "language") ?? StreamingParsingHelpers.JsonString(cap, "lang") ?? "";
                        if (!lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)) continue;
                        if (StreamingParsingHelpers.TryHttpsUri(StreamingParsingHelpers.JsonString(cap, "url")) is { } subUrl)
                        {
                            subs.Add(new Subtitle("English", "en", subUrl));
                        }
                    }
                }

                return (stream, Languages.Arrange(subs));
            }
            catch (JsonException)
            {
                // Fall back to direct HLS URL extraction.
            }
        }

        return (StreamingParsingHelpers.ExtractFirstHlsUri(content), []);
    }

    public override async Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        var html = await Http.TextAsync(new Uri(Origin, Path(film, season, episode)), ct, headers: Headers, open: true).ConfigureAwait(false);
        var (stream, subs) = ParsePayload(html);
        if (stream is null)
        {
            throw new ProviderException("not listed");
        }

        return await VerifyAndBuildAsync(stream, "HLS", Headers, film, season, episode, subs.Count > 0 ? subs : null, ct, fetchFallbackSubtitles: subs.Count == 0).ConfigureAwait(false);
    }
}
