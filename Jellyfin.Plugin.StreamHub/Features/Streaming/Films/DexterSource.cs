using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Curated recommendation entry parsed from dexter.pw homepage JSON-LD ItemList.
/// </summary>
public sealed record DexterCatalogItem(int TmdbId, FilmKind Kind, string Title, string Slug);

/// <summary>
/// Resolves Movies and TV episodes from dexter.pw JSON download endpoints and a.111477.xyz HTTPS directory indexes.
/// </summary>
public sealed class DexterSource(SafeHttp http) : IFilmSource, IDisposable
{
    public const string BaseOrigin = "https://dexter.pw";
    private static readonly Uri BaseUri = new(BaseOrigin);
    private static readonly Regex AnchorHref = new(
        @"<a\b[^>]*\bhref\s*=\s*[""']([^""'#?]+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Singleline,
        TimeSpan.FromSeconds(2));
    private static readonly Regex JsonLdScript = new(
        @"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline,
        TimeSpan.FromSeconds(2));
    private static readonly Regex ItemPathRx = new(
        @"^/(movie|show)/(\d+)-([a-z0-9-]+)$",
        RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1));

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 1000 });
    private readonly InFlight<IReadOnlyList<ResolvedVideo>> _inFlight = new(TimeSpan.FromSeconds(30));

    public string Id => "dexter";
    public string Name => "Dexter";

    public Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct)
    {
        if (film.Id <= 0)
        {
            throw new ProviderException("Dexter requires a valid TMDB ID.");
        }

        var key = film.Kind == FilmKind.Movie
            ? $"movie:{film.Id}"
            : $"tv:{film.Id}:{season ?? 1}:{episode ?? 1}";

        if (_cache.TryGetValue<IReadOnlyList<ResolvedVideo>>(key, out var cached) && cached is not null)
        {
            return Task.FromResult(cached);
        }

        return _inFlight.GetAsync(key, async token =>
        {
            var apiUri = film.Kind == FilmKind.Movie
                ? new Uri(BaseUri, $"/api/downloads/movie/{film.Id}")
                : new Uri(BaseUri, $"/api/downloads/tv/{film.Id}/{season ?? 1}/{episode ?? 1}");

            var json = await http.TextAsync(apiUri, token).ConfigureAwait(false);
            var folderUri = ParseFolderUrl(json);
            if (folderUri is null)
            {
                throw new ProviderException("Dexter returned no folder URL for this title.");
            }

            var html = await http.TextAsync(folderUri, token).ConfigureAwait(false);
            var videos = ParseDirectoryIndex(folderUri, html, FilmSources.MaxHeight, FilmSources.PreferH264);
            if (videos.Count == 0)
            {
                throw new ProviderException("No playable video files found in Dexter directory index.");
            }

            _cache.Set(key, videos, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30)
            });
            return videos;
        }, ct);
    }

    public async Task<IReadOnlyList<DexterCatalogItem>> GetFeaturedRecommendationsAsync(CancellationToken ct)
    {
        var html = await http.TextAsync(BaseUri, ct).ConfigureAwait(false);
        return ParseHomepageRecommendations(html);
    }

    public static Uri? ParseFolderUrl(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("folder", out var folderEl))
            {
                return null;
            }

            var raw = folderEl.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                return null;
            }

            if (uri.Scheme != Uri.UriSchemeHttps)
            {
                return null;
            }

            var host = uri.IdnHost;
            var allowed = string.Equals(host, "111477.xyz", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".111477.xyz", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "dexter.pw", StringComparison.OrdinalIgnoreCase);
            return allowed ? uri : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<ResolvedVideo> ParseDirectoryIndex(Uri folderUri, string html, int? maxHeight, bool preferH264)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var mediaUris = new List<(Uri Uri, string FileName, int Height, bool? H264, bool IsRemux)>();
        var subtitles = new List<Subtitle>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in AnchorHref.Matches(html))
        {
            var rawHref = WebUtility.HtmlDecode(match.Groups[1].Value.Trim());
            if (string.IsNullOrWhiteSpace(rawHref) || rawHref.EndsWith("/", StringComparison.Ordinal) || rawHref.StartsWith("..", StringComparison.Ordinal))
            {
                continue;
            }

            if (!Uri.TryCreate(folderUri, rawHref, out var targetUri) || targetUri.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            if (!seen.Add(targetUri.AbsoluteUri))
            {
                continue;
            }

            var fileName = Uri.UnescapeDataString(targetUri.Segments.LastOrDefault() ?? rawHref);
            var lower = fileName.ToLowerInvariant();
            if (lower.EndsWith(".srt", StringComparison.Ordinal) || lower.EndsWith(".vtt", StringComparison.Ordinal))
            {
                var (lang, label) = DetectSubtitleLanguage(fileName);
                subtitles.Add(new Subtitle(label, lang, targetUri));
                continue;
            }

            if (lower.EndsWith(".mkv", StringComparison.Ordinal)
                || lower.EndsWith(".mp4", StringComparison.Ordinal)
                || lower.EndsWith(".m4v", StringComparison.Ordinal)
                || lower.EndsWith(".webm", StringComparison.Ordinal))
            {
                var height = DetectHeight(lower);
                var h264 = DetectH264(lower);
                var isRemux = lower.Contains("remux", StringComparison.Ordinal);
                mediaUris.Add((targetUri, fileName, height, h264, isRemux));
            }
        }

        var orderedSubs = Languages.Arrange(subtitles);
        var ranked = mediaUris
            .OrderBy(m => maxHeight is { } cap && m.Height > cap ? 1 : 0)
            .ThenByDescending(m => m.Height)
            .ThenByDescending(m => preferH264 && m.H264 == true)
            .ThenBy(m => m.IsRemux ? 1 : 0)
            .ToArray();

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Referer"] = BaseOrigin + "/"
        };

        return ranked.Select(m =>
        {
            var q = m.Height >= 2000 ? "4K" : m.Height > 0 ? $"{m.Height}p" : "HD";
            var codec = m.H264 switch { true => " H.264", false => " HEVC", _ => "" };
            return new ResolvedVideo(
                m.Uri,
                $"{q}{codec}".Trim(),
                headers,
                HardcodedEnglishSubtitles: false,
                Hls: false,
                Subtitles: orderedSubs);
        }).ToArray();
    }

    public static IReadOnlyList<DexterCatalogItem> ParseHomepageRecommendations(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var results = new List<DexterCatalogItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in JsonLdScript.Matches(html))
        {
            var rawJson = match.Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (!doc.RootElement.TryGetProperty("itemListElement", out var elements) || elements.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var el in elements.EnumerateArray())
                {
                    var url = el.TryGetProperty("url", out var urlEl) ? urlEl.GetString() : null;
                    var name = el.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var itemUri))
                    {
                        continue;
                    }

                    var pathMatch = ItemPathRx.Match(itemUri.AbsolutePath);
                    if (!pathMatch.Success || !int.TryParse(pathMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId))
                    {
                        continue;
                    }

                    var kind = string.Equals(pathMatch.Groups[1].Value, "show", StringComparison.OrdinalIgnoreCase)
                        ? FilmKind.Tv
                        : FilmKind.Movie;
                    var key = $"{kind}:{tmdbId}";
                    if (!seen.Add(key))
                    {
                        continue;
                    }

                    var slug = pathMatch.Groups[3].Value;
                    var title = string.IsNullOrWhiteSpace(name) ? slug.Replace('-', ' ') : name.Trim();
                    results.Add(new DexterCatalogItem(tmdbId, kind, title, slug));
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON-LD blocks on page.
            }
        }

        return results;
    }

    private static int DetectHeight(string lower)
    {
        if (lower.Contains("2160p", StringComparison.Ordinal) || lower.Contains("4k", StringComparison.Ordinal) || lower.Contains("uhd", StringComparison.Ordinal))
        {
            return 2160;
        }

        if (lower.Contains("1080p", StringComparison.Ordinal))
        {
            return 1080;
        }

        if (lower.Contains("720p", StringComparison.Ordinal))
        {
            return 720;
        }

        return lower.Contains("480p", StringComparison.Ordinal) ? 480 : 1080;
    }

    private static bool? DetectH264(string lower)
    {
        if (lower.Contains("x264", StringComparison.Ordinal) || lower.Contains("h264", StringComparison.Ordinal) || lower.Contains("h.264", StringComparison.Ordinal) || lower.Contains("avc", StringComparison.Ordinal))
        {
            return true;
        }

        if (lower.Contains("x265", StringComparison.Ordinal) || lower.Contains("h265", StringComparison.Ordinal) || lower.Contains("h.265", StringComparison.Ordinal) || lower.Contains("hevc", StringComparison.Ordinal) || lower.Contains("av1", StringComparison.Ordinal))
        {
            return false;
        }

        return null;
    }

    private static (string Lang, string Label) DetectSubtitleLanguage(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        if (lower.Contains(".de.", StringComparison.Ordinal) || lower.Contains(".ger.", StringComparison.Ordinal) || lower.Contains("german", StringComparison.Ordinal))
        {
            return ("ger", "German");
        }

        return ("eng", "English");
    }

    public void Dispose() => _cache.Dispose();
}
