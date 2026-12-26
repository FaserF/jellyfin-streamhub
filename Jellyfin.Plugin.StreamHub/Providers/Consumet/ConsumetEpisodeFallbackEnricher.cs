using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal sealed record ExistingNfoHints(
    string? Title,
    int? Year,
    string? TvdbId,
    string? TmdbId,
    string? ImdbId,
    string? TvMazeId);

/// <summary>
/// Multi-source metadata fallback helper (TVMaze + Jikan/MAL + NFO ID hints + AniList candidate scoring)
/// so anime episodes and movies never get stuck with missing titles or placeholder plots.
/// </summary>
internal static partial class ConsumetEpisodeFallbackEnricher
{
    private static readonly Regex YearSuffixRegex = new(@"\s*\((?<year>19\d{2}|20\d{2})\)\s*$", RegexOptions.Compiled);
    private static readonly Regex MovieNumNoiseRegex = new(@"\bmovie\s+\d+\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);

    internal static ExistingNfoHints? ReadExistingNfoHints(params string[] nfoPaths)
    {
        foreach (var path in nfoPaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            try
            {
                var doc = XDocument.Load(path);
                var root = doc.Root;
                if (root == null)
                {
                    continue;
                }

                var title = root.Element("title")?.Value?.Trim();
                int? year = int.TryParse(root.Element("year")?.Value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) && y > 1900 ? y : null;
                var tvdb = root.Element("tvdbid")?.Value?.Trim()
                    ?? root.Elements("uniqueid").FirstOrDefault(e => string.Equals((string?)e.Attribute("type"), "tvdb", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                var tmdb = root.Element("tmdbid")?.Value?.Trim()
                    ?? root.Elements("uniqueid").FirstOrDefault(e => string.Equals((string?)e.Attribute("type"), "tmdb", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                var imdb = root.Element("imdbid")?.Value?.Trim()
                    ?? root.Element("imdb_id")?.Value?.Trim()
                    ?? root.Elements("uniqueid").FirstOrDefault(e => string.Equals((string?)e.Attribute("type"), "imdb", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                var tvmaze = root.Element("tvmazeid")?.Value?.Trim();

                return new ExistingNfoHints(title, year, tvdb, tmdb, imdb, tvmaze);
            }
            catch (Exception)
            {
                // Ignore malformed existing NFO; caller will re-enrich.
            }
        }

        return null;
    }

    internal static (string CleanTitle, int? PreferredYear) SplitYearFromTitle(string title)
    {
        var trimmed = (title ?? string.Empty).Trim();
        var m = YearSuffixRegex.Match(trimmed);
        if (m.Success && int.TryParse(m.Groups["year"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year))
        {
            return (trimmed[..m.Index].Trim(), year);
        }

        return (trimmed, null);
    }

    internal static string StripMovieNumberNoise(string title) =>
        Regex.Replace(MovieNumNoiseRegex.Replace(title, string.Empty), @"\s{2,}", " ").Trim();

    internal static string StripArcNoise(string title)
    {
        var cleaned = Regex.Replace(title ?? string.Empty, @"\s+(?:war of the .+? arc|.+? arc|second season|2nd season)\s*$", string.Empty, RegexOptions.IgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? (title ?? string.Empty).Trim() : cleaned;
    }

    internal static JsonElement? SelectBestAniListCandidate(
        JsonElement mediaArray,
        string searchTitle,
        int? preferredYear,
        bool expectMovie)
    {
        if (mediaArray.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var normSearch = NormalizeKey(searchTitle);
        JsonElement? best = null;
        var bestScore = int.MinValue;

        foreach (var item in mediaArray.EnumerateArray())
        {
            var score = 0;
            var format = item.TryGetProperty("format", out var fmtEl) && fmtEl.ValueKind == JsonValueKind.String
                ? fmtEl.GetString()
                : null;

            if (expectMovie)
            {
                if (string.Equals(format, "MOVIE", StringComparison.OrdinalIgnoreCase)) score += 60;
                else if (string.Equals(format, "TV", StringComparison.OrdinalIgnoreCase)) score -= 40;
            }
            else
            {
                if (string.Equals(format, "TV", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(format, "TV_SHORT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(format, "ONA", StringComparison.OrdinalIgnoreCase))
                {
                    score += 35;
                }
                else if (string.Equals(format, "MOVIE", StringComparison.OrdinalIgnoreCase))
                {
                    score -= 35;
                }
            }

            if (preferredYear.HasValue &&
                item.TryGetProperty("startDate", out var sdEl) &&
                sdEl.ValueKind == JsonValueKind.Object &&
                sdEl.TryGetProperty("year", out var yEl) &&
                yEl.TryGetInt32(out var yVal))
            {
                if (yVal == preferredYear.Value) score += 35;
                else if (Math.Abs(yVal - preferredYear.Value) <= 1) score += 10;
            }

            if (item.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.Object)
            {
                var en = tEl.TryGetProperty("english", out var eEl) && eEl.ValueKind == JsonValueKind.String ? eEl.GetString() : null;
                var rom = tEl.TryGetProperty("romaji", out var rEl) && rEl.ValueKind == JsonValueKind.String ? rEl.GetString() : null;
                var normEn = NormalizeKey(en);
                var normRom = NormalizeKey(rom);

                if ((!string.IsNullOrEmpty(normEn) && normEn == normSearch) ||
                    (!string.IsNullOrEmpty(normRom) && normRom == normSearch))
                {
                    score += 100;
                }
                else if ((!string.IsNullOrEmpty(normEn) && (normEn.Contains(normSearch, StringComparison.Ordinal) || normSearch.Contains(normEn, StringComparison.Ordinal))) ||
                         (!string.IsNullOrEmpty(normRom) && (normRom.Contains(normSearch, StringComparison.Ordinal) || normSearch.Contains(normRom, StringComparison.Ordinal))))
                {
                    score += 45;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = item.Clone();
            }
        }

        return best;
    }

    internal static async Task EnrichMissingEpisodesAsync(
        HttpClient httpClient,
        Dictionary<int, EnrichedEpisodeMeta> episodes,
        int targetSeason,
        string? searchTitle,
        ExistingNfoHints? hints,
        string? tvdbId,
        string? imdbId,
        int? malId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var effTvdb = !string.IsNullOrWhiteSpace(tvdbId) ? tvdbId : hints?.TvdbId;
        var effImdb = !string.IsNullOrWhiteSpace(imdbId) ? imdbId : hints?.ImdbId;
        var effTvMaze = hints?.TvMazeId;
        var needsEpisodes = episodes.Count == 0 || episodes.Values.Any(e =>
            string.IsNullOrWhiteSpace(e.Title) ||
            string.IsNullOrWhiteSpace(e.Overview) ||
            Services.AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(e.Title));

        if (!needsEpisodes)
        {
            return;
        }

        // 1. TVMaze: free, no auth, provides English episode titles + plots + airdates + images
        await TryEnrichFromTvMazeAsync(httpClient, episodes, targetSeason, effTvMaze, effTvdb, effImdb, searchTitle, logger, cancellationToken).ConfigureAwait(false);

        // 2. Jikan (MyAnimeList): fill any remaining missing/generic episode titles
        var stillMissingTitles = episodes.Count == 0 || episodes.Values.Any(e =>
            string.IsNullOrWhiteSpace(e.Title) || Services.AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(e.Title));
        if (stillMissingTitles && malId is > 0)
        {
            await TryEnrichFromJikanEpisodesAsync(httpClient, episodes, malId.Value, logger, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task<string?> TryFetchJikanSynopsisAsync(
        HttpClient httpClient,
        int malId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var (_, synopsis) = await TryFetchJikanMetaAsync(httpClient, malId, logger, cancellationToken).ConfigureAwait(false);
        return synopsis;
    }

    internal static async Task<(string? TitleEnglish, string? Synopsis)> TryFetchJikanMetaAsync(
        HttpClient httpClient,
        int malId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (malId <= 0)
        {
            return (null, null);
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await httpClient.GetAsync($"https://api.jikan.moe/v4/anime/{malId}", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (null, null);
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("data", out var dataEl))
            {
                string? enTitle = dataEl.TryGetProperty("title_english", out var teEl) && teEl.ValueKind == JsonValueKind.String
                    ? teEl.GetString()?.Trim()
                    : null;
                string? syn = dataEl.TryGetProperty("synopsis", out var synEl) && synEl.ValueKind == JsonValueKind.String
                    ? synEl.GetString()?.Trim()
                    : null;
                return (string.IsNullOrWhiteSpace(enTitle) ? null : enTitle, string.IsNullOrWhiteSpace(syn) ? null : syn);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Jikan metadata fallback failed for MAL {MalId}", malId);
        }

        return (null, null);
    }

    private static async Task TryEnrichFromTvMazeAsync(
        HttpClient httpClient,
        Dictionary<int, EnrichedEpisodeMeta> episodes,
        int targetSeason,
        string? tvMazeId,
        string? tvdbId,
        string? imdbId,
        string? searchTitle,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));

            var resolvedId = tvMazeId;
            if (string.IsNullOrWhiteSpace(resolvedId) && !string.IsNullOrWhiteSpace(tvdbId))
            {
                resolvedId = await LookupTvMazeShowIdAsync(httpClient, $"https://api.tvmaze.com/lookup/shows?thetvdb={Uri.EscapeDataString(tvdbId)}", cts.Token).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(resolvedId) && !string.IsNullOrWhiteSpace(imdbId))
            {
                resolvedId = await LookupTvMazeShowIdAsync(httpClient, $"https://api.tvmaze.com/lookup/shows?imdb={Uri.EscapeDataString(imdbId)}", cts.Token).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(resolvedId) && !string.IsNullOrWhiteSpace(searchTitle))
            {
                var (clean, _) = SplitYearFromTitle(searchTitle);
                resolvedId = await LookupTvMazeShowIdAsync(httpClient, $"https://api.tvmaze.com/singlesearch/shows?q={Uri.EscapeDataString(clean)}", cts.Token).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(resolvedId))
            {
                return;
            }

            using var epResp = await httpClient.GetAsync($"https://api.tvmaze.com/shows/{Uri.EscapeDataString(resolvedId)}/episodes", cts.Token).ConfigureAwait(false);
            if (!epResp.IsSuccessStatusCode)
            {
                return;
            }

            using var doc = JsonDocument.Parse(await epResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var seasonWanted = targetSeason <= 0 ? 1 : targetSeason;
            foreach (var epEl in doc.RootElement.EnumerateArray())
            {
                var sNum = epEl.TryGetProperty("season", out var sEl) && sEl.TryGetInt32(out var sv) ? sv : 1;
                if (sNum != seasonWanted)
                {
                    continue;
                }

                if (!epEl.TryGetProperty("number", out var nEl) || !nEl.TryGetInt32(out var epNum) || epNum <= 0)
                {
                    continue;
                }

                var title = epEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString()?.Trim() : null;
                var summary = epEl.TryGetProperty("summary", out var sumEl) && sumEl.ValueKind == JsonValueKind.String
                    ? HtmlTagRegex.Replace(sumEl.GetString() ?? string.Empty, string.Empty).Trim()
                    : null;
                var airDate = epEl.TryGetProperty("airdate", out var adEl) && adEl.ValueKind == JsonValueKind.String ? adEl.GetString()?.Trim() : null;
                string? image = null;
                if (epEl.TryGetProperty("image", out var imgEl) && imgEl.ValueKind == JsonValueKind.Object)
                {
                    image = (imgEl.TryGetProperty("original", out var origEl) && origEl.ValueKind == JsonValueKind.String ? origEl.GetString() : null)
                        ?? (imgEl.TryGetProperty("medium", out var medEl) && medEl.ValueKind == JsonValueKind.String ? medEl.GetString() : null);
                }

                double? rating = epEl.TryGetProperty("rating", out var rEl) &&
                                 rEl.ValueKind == JsonValueKind.Object &&
                                 rEl.TryGetProperty("average", out var avgEl) &&
                                 avgEl.TryGetDouble(out var avg) && avg > 0
                    ? Math.Round(avg, 1)
                    : null;

                MergeEpisodeMeta(episodes, epNum, title, summary, airDate, image, rating);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "TVMaze episode fallback failed for {Title}", searchTitle);
        }
    }

}
