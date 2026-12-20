using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Shared HTTP, JSON, HLS playlist, and TMDB URL helpers used across all direct Film and Anime providers.
/// </summary>
public static class StreamingParsingHelpers
{
    private static readonly Uri SubtitleOrigin = new("https://vidly.pro/");

    public static string? JsonString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static Uri? TryHttpsUri(string? raw, Uri? relativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var created = relativeTo is null
            ? Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var abs) ? abs : null
            : Uri.TryCreate(relativeTo, raw.Trim(), out var rel) ? rel : null;

        return created is not null && string.Equals(created.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? created
            : null;
    }

    public static string BuildTmdbPath(Film film, int? season, int? episode) =>
        film.Kind == FilmKind.Movie
            ? $"movie/{film.Id.ToString(CultureInfo.InvariantCulture)}"
            : $"tv/{film.Id.ToString(CultureInfo.InvariantCulture)}/{season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}/{episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}";

    public static Uri? ExtractFirstHlsUri(string text, Uri? relativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var rx = new Regex(@"https://[^\s""'<>\\]+\.m3u8[^\s""'<>\\]*", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        foreach (Match match in rx.Matches(text))
        {
            var candidate = match.Value.Replace("\\/", "/", StringComparison.Ordinal);
            if (TryHttpsUri(candidate, relativeTo) is { } uri)
            {
                return uri;
            }
        }

        return null;
    }

    public static async Task EnsureHlsPlaylistAsync(
        SafeHttp http,
        Uri stream,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken ct)
    {
        var text = await http.TextAsync(stream, ct, headers: headers, open: true).ConfigureAwait(false);
        if (!text.TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("#EXTM3U", StringComparison.Ordinal))
        {
            throw new ProviderException("the player did not return an HLS playlist");
        }
    }

    public static IReadOnlyList<Subtitle> ParseVidlySubtitles(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("subtitles", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var found = new List<Subtitle>();
        foreach (var item in list.EnumerateArray())
        {
            if (JsonString(item, "lang") is not "en" || TryHttpsUri(JsonString(item, "url")) is not { } url)
            {
                continue;
            }

            found.Add(new Subtitle(JsonString(item, "label") ?? "English", "en", url));
        }

        return Languages.Arrange(found);
    }

    public static async Task<IReadOnlyList<Subtitle>> FetchFallbackSubtitlesAsync(
        SafeHttp http,
        Film film,
        int? season,
        int? episode,
        CancellationToken ct)
    {
        try
        {
            var query = film.Kind == FilmKind.Movie
                ? $"api/subtitles?kind=movie&tmdb={film.Id.ToString(CultureInfo.InvariantCulture)}"
                : $"api/subtitles?kind=tv&tmdb={film.Id.ToString(CultureInfo.InvariantCulture)}&s={season.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}&e={episode.GetValueOrDefault(1).ToString(CultureInfo.InvariantCulture)}";
            var json = await http.TextAsync(new Uri(SubtitleOrigin, query), ct, open: true).ConfigureAwait(false);
            return ParseVidlySubtitles(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ProviderException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return [];
        }
    }
}
