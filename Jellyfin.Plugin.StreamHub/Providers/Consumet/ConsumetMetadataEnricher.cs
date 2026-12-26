using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Enriches Consumet anime series and episodes with AniList + ani.zip metadata
/// (titles, plots, IMDb/TMDB/TVDB IDs, ratings, air dates, posters, and banners).
/// </summary>
internal static partial class ConsumetMetadataEnricher
{
    private const string AniListQuery = """
        query ($search: String) {
          Page(page: 1, perPage: 10) {
            media(search: $search, type: ANIME) {
              id
              idMal
              format
              duration
              startDate { year }
              title { english romaji native }
              description(asHtml: false)
              averageScore
              genres
              coverImage { extraLarge large }
              bannerImage
              studios(isMain: true) { nodes { name } }
              relations {
                edges {
                  relationType
                  node {
                    format
                    title { english romaji }
                  }
                }
              }
            }
          }
        }
        """;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime FetchedUtc, ConsumetWatchResponse Watch)> WatchCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> WatchNegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime FetchedUtc, EnrichedSeriesMeta Meta)> SeriesCache = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<ConsumetWatchResponse?> FetchWatchMetadataAsync(
        HttpClient httpClient,
        string strmUrl,
        string? consumetApiUrl,
        ILogger logger,
        CancellationToken cancellationToken,
        double timeoutSeconds = 12,
        string? preferredAudio = null)
    {
        string baseWatchUrl;
        var m3u8Match = System.Text.RegularExpressions.Regex.Match(
            strmUrl,
            @"^(https?://[^/]+)/anime/([^/]+)/stream/([^/]+)/master\.m3u8",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m3u8Match.Success)
        {
            baseWatchUrl = $"{m3u8Match.Groups[1].Value}/anime/{m3u8Match.Groups[2].Value}/watch/{Uri.EscapeDataString(m3u8Match.Groups[3].Value)}";
        }
        else
        {
            var mkvMatch = System.Text.RegularExpressions.Regex.Match(
                strmUrl,
                @"/AnimeKai/(?:Stream/consumet|ConsumetHls)/([^/]+)/([^/?]+)(?:\.mkv|/master\.m3u8)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!mkvMatch.Success)
            {
                return null;
            }

            var baseUrl = string.IsNullOrWhiteSpace(consumetApiUrl) ? "http://consumet-proxy:3000/" : (consumetApiUrl.EndsWith('/') ? consumetApiUrl : consumetApiUrl + "/");
            baseWatchUrl = $"{baseUrl}anime/{mkvMatch.Groups[1].Value}/watch/{Uri.EscapeDataString(mkvMatch.Groups[2].Value)}";
        }

        var primaryCat = string.Equals(preferredAudio?.Trim(), "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        var alternateCat = primaryCat == "dub" ? "sub" : "dub";

        var primary = await FetchSingleWatchCategoryAsync(httpClient, baseWatchUrl, primaryCat, logger, cancellationToken, timeoutSeconds).ConfigureAwait(false);
        var needsFallback = primary == null ||
                            primary.Intro == null ||
                            primary.Outro == null ||
                            primary.DurationSeconds is null or <= 0;
        if (!needsFallback)
        {
            return primary;
        }

        var alternate = await FetchSingleWatchCategoryAsync(httpClient, baseWatchUrl, alternateCat, logger, cancellationToken, timeoutSeconds).ConfigureAwait(false);
        if (primary == null)
        {
            return alternate;
        }

        if (alternate == null)
        {
            return primary;
        }

        return new ConsumetWatchResponse
        {
            Sources = primary.Sources is { Count: > 0 } ? primary.Sources : (alternate.Sources ?? new()),
            Subtitles = primary.Subtitles is { Count: > 0 } ? primary.Subtitles : (alternate.Subtitles ?? new()),
            DurationSeconds = primary.DurationSeconds is > 0 ? primary.DurationSeconds : alternate.DurationSeconds,
            Intro = primary.Intro ?? alternate.Intro,
            Outro = primary.Outro ?? alternate.Outro
        };
    }

    private static async Task<ConsumetWatchResponse?> FetchSingleWatchCategoryAsync(
        HttpClient httpClient,
        string baseWatchUrl,
        string category,
        ILogger logger,
        CancellationToken cancellationToken,
        double timeoutSeconds)
    {
        var sep = baseWatchUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var watchUrl = $"{baseWatchUrl}{sep}category={Uri.EscapeDataString(category)}";

        if (WatchCache.TryGetValue(watchUrl, out var cached) && (DateTime.UtcNow - cached.FetchedUtc).TotalMinutes < 30)
        {
            return cached.Watch;
        }

        if (WatchNegativeCache.TryGetValue(watchUrl, out var retryAfter) && DateTime.UtcNow < retryAfter)
        {
            return null;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 30)));
            var res = await httpClient.GetAsync(watchUrl, cts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                WatchNegativeCache[watchUrl] = DateTime.UtcNow.AddSeconds(60);
                return null;
            }

            var json = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var watch = JsonSerializer.Deserialize<ConsumetWatchResponse>(json);
            if (watch != null)
            {
                WatchCache[watchUrl] = (DateTime.UtcNow, watch);
                WatchNegativeCache.TryRemove(watchUrl, out _);
            }

            return watch;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            WatchNegativeCache[watchUrl] = DateTime.UtcNow.AddSeconds(60);
            logger.LogDebug(ex, "Could not fetch Consumet watch metadata from {Url}", watchUrl);
            return null;
        }
    }

    internal static Task<EnrichedSeriesMeta?> FetchAsync(
        HttpClient httpClient,
        string searchTitle,
        ILogger logger,
        CancellationToken cancellationToken)
        => FetchAsync(httpClient, searchTitle, logger, cancellationToken, expectMovie: false, targetSeason: 1, nfoHints: null);

    private static readonly (Regex Pattern, string Replacement)[] KnownSlugTitleFixes =
    [
        (new Regex(@"\bfatestay\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Fate/stay"),
        (new Regex(@"\bsteinsgate\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Steins;Gate"),
        (new Regex(@"\brezero\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Re:Zero"),
        (new Regex(@"\bdgrayman\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "D.Gray-man")
    ];

    internal static string NormalizeSlugOrTitleForLookup(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var normalized = raw.Trim();
        if (!normalized.Contains(' ', StringComparison.Ordinal) &&
            normalized.Contains('-', StringComparison.Ordinal) &&
            string.Equals(normalized, normalized.ToLowerInvariant(), StringComparison.Ordinal))
        {
            normalized = Regex.Replace(normalized, @"-(?=[0-9a-f]*\d)[0-9a-f]{5}(?:-\d+)?$", string.Empty, RegexOptions.IgnoreCase);
            normalized = Regex.Replace(normalized, @"-(?!(?:19|20)\d{2}$)\d{3,}$", string.Empty);
            normalized = normalized.Replace('-', ' ');
        }

        foreach (var (pattern, replacement) in KnownSlugTitleFixes)
        {
            normalized = pattern.Replace(normalized, replacement);
        }

        return Regex.Replace(normalized, @"\s+", " ").Trim();
    }

    internal static async Task<EnrichedSeriesMeta?> FetchAsync(
        HttpClient httpClient,
        string searchTitle,
        ILogger logger,
        CancellationToken cancellationToken,
        bool expectMovie,
        int targetSeason = 1,
        ExistingNfoHints? nfoHints = null)
    {
        if (string.IsNullOrWhiteSpace(searchTitle))
        {
            return null;
        }

        var normalizedSearch = NormalizeSlugOrTitleForLookup(searchTitle);
        var (cleanTitle, preferredYear) = ConsumetEpisodeFallbackEnricher.SplitYearFromTitle(normalizedSearch);
        if (targetSeason <= 1)
        {
            preferredYear ??= nfoHints?.Year;
        }
        var cacheKey = $"{cleanTitle}|m={expectMovie}|s={targetSeason}|y={preferredYear}";
        if (SeriesCache.TryGetValue(cacheKey, out var cachedSeries) && (DateTime.UtcNow - cachedSeries.FetchedUtc).TotalHours < 12)
        {
            return cachedSeries.Meta;
        }

        try
        {
            var selectedMedia = await QueryBestAniListMediaAsync(httpClient, cleanTitle, preferredYear, expectMovie, cancellationToken).ConfigureAwait(false);
            if (!selectedMedia.HasValue)
            {
                var alt = expectMovie
                    ? ConsumetEpisodeFallbackEnricher.StripMovieNumberNoise(cleanTitle)
                    : ConsumetEpisodeFallbackEnricher.StripArcNoise(cleanTitle);
                if (!string.Equals(alt, cleanTitle, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(alt))
                {
                    selectedMedia = await QueryBestAniListMediaAsync(httpClient, alt, preferredYear, expectMovie, cancellationToken).ConfigureAwait(false);
                }

                // Movie fallback: retry subtitle after "movie"/":"/"-" or trailing two words (e.g. Donghua Pinyin titles like "Sword Dao Chen Xin" -> "Chen Xin")
                if (!selectedMedia.HasValue && expectMovie)
                {
                    var subtitle = Regex.Replace(cleanTitle, @"^.*?(?:\bmovie\b\s*[:-]*\s*|:\s+|\s+-\s+)", string.Empty, RegexOptions.IgnoreCase).Trim();
                    var candidates = new List<string>();
                    if (!string.IsNullOrWhiteSpace(subtitle) && !string.Equals(subtitle, cleanTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        candidates.Add(subtitle);
                    }

                    var words = cleanTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length >= 3)
                    {
                        candidates.Add($"{words[^2]} {words[^1]}");
                    }

                    foreach (var cand in candidates)
                    {
                        var probed = await QueryBestAniListMediaAsync(httpClient, cand, preferredYear, expectMovie: true, cancellationToken).ConfigureAwait(false);
                        if (probed.HasValue)
                        {
                            var candTokens = cand.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            var tObj = probed.Value.TryGetProperty("title", out var ptEl) ? ptEl : default;
                            var allTitles = $"{GetStr(tObj, "english")} {GetStr(tObj, "romaji")}".ToLowerInvariant();
                            if (candTokens.All(tok => tok.Length >= 2 && allTitles.Contains(tok, StringComparison.Ordinal)))
                            {
                                selectedMedia = probed;
                                break;
                            }
                        }
                    }
                }
            }

            if (!selectedMedia.HasValue)
            {
                if (!selectedMedia.HasValue && expectMovie)
                {
                    var jikanMovie = await TryFetchJikanMovieMetaAsync(httpClient, cleanTitle, logger, cancellationToken).ConfigureAwait(false);
                    if (jikanMovie != null)
                    {
                        SeriesCache[cacheKey] = (DateTime.UtcNow, jikanMovie);
                        return jikanMovie;
                    }
                }

                if (!expectMovie)
                {
                    var fallbackEps = new Dictionary<int, EnrichedEpisodeMeta>();
                    await ConsumetEpisodeFallbackEnricher.EnrichMissingEpisodesAsync(
                        httpClient, fallbackEps, targetSeason, cleanTitle, nfoHints, nfoHints?.TvdbId, nfoHints?.ImdbId, null, logger, cancellationToken).ConfigureAwait(false);
                    if (fallbackEps.Count > 0)
                    {
                        var fbResult = new EnrichedSeriesMeta(
                            nfoHints?.Title ?? cleanTitle,
                            null,
                            string.Empty,
                            null,
                            null,
                            Array.Empty<string>(),
                            null,
                            null,
                            nfoHints?.ImdbId,
                            nfoHints?.TmdbId,
                            nfoHints?.TvdbId,
                            fallbackEps,
                            false);
                        SeriesCache[cacheKey] = (DateTime.UtcNow, fbResult);
                        return fbResult;
                    }
                }

                return null;
            }

            var mediaEl = selectedMedia.Value;

            var alId = mediaEl.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var idVal) ? idVal : 0;
            int? malId = mediaEl.TryGetProperty("idMal", out var malEl) && malEl.TryGetInt32(out var malVal) && malVal > 0 ? malVal : null;
            int? runtimeMinutes = mediaEl.TryGetProperty("duration", out var durEl) && durEl.TryGetInt32(out var durVal) && durVal > 0 ? durVal : null;
            int? releaseYear = mediaEl.TryGetProperty("startDate", out var sdEl) && sdEl.ValueKind == JsonValueKind.Object &&
                               sdEl.TryGetProperty("year", out var yrEl) && yrEl.TryGetInt32(out var yrVal) && yrVal > 1900 ? yrVal : null;
            var alFormat = GetStr(mediaEl, "format");
            var isMovie = string.Equals(alFormat, "MOVIE", StringComparison.OrdinalIgnoreCase);

            string? parentTitle = null;
            if (mediaEl.TryGetProperty("relations", out var relEl) &&
                relEl.TryGetProperty("edges", out var edgesEl) &&
                edgesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var edge in edgesEl.EnumerateArray())
                {
                    var relType = GetStr(edge, "relationType");
                    if (!string.Equals(relType, "PARENT", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(relType, "PREQUEL", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var nodeFmt = edge.TryGetProperty("node", out var nodeEl) ? GetStr(nodeEl, "format") : null;
                    if ((string.Equals(nodeFmt, "TV", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(nodeFmt, "ONA", StringComparison.OrdinalIgnoreCase)) &&
                        nodeEl.TryGetProperty("title", out var ntEl))
                    {
                        parentTitle = GetStr(ntEl, "english") ?? GetStr(ntEl, "romaji");
                        if (!string.IsNullOrWhiteSpace(parentTitle))
                        {
                            break;
                        }
                    }
                }
            }
            var titleEl = mediaEl.TryGetProperty("title", out var tEl) ? tEl : default;
            var enTitle = GetStr(titleEl, "english");
            var romajiTitle = GetStr(titleEl, "romaji");
            var title = ConsumetTitleResolver.SelectPreferredTitle(
                canonicalFolderTitle: null,
                localizedTmdbTitle: null,
                anilistEnglish: enTitle,
                jikanEnglish: null,
                parentEnglish: parentTitle,
                romaji: romajiTitle,
                fallback: searchTitle);

            var plot = CleanDescription(GetStr(mediaEl, "description"));
            double? rating = mediaEl.TryGetProperty("averageScore", out var scEl) && scEl.TryGetDouble(out var scVal) && scVal > 0
                ? Math.Round(scVal / 10.0, 1)
                : null;

            var genres = new List<string>();
            if (mediaEl.TryGetProperty("genres", out var gEl) && gEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in gEl.EnumerateArray())
                {
                    var gv = g.GetString();
                    if (!string.IsNullOrWhiteSpace(gv))
                    {
                        genres.Add(gv);
                    }
                }
            }

            string? studio = null;
            if (mediaEl.TryGetProperty("studios", out var stEl) &&
                stEl.TryGetProperty("nodes", out var nodesEl) &&
                nodesEl.ValueKind == JsonValueKind.Array)
            {
                studio = nodesEl.EnumerateArray().Select(n => GetStr(n, "name")).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            }

            string? posterUrl = null;
            if (mediaEl.TryGetProperty("coverImage", out var covEl))
            {
                posterUrl = GetStr(covEl, "extraLarge") ?? GetStr(covEl, "large");
            }

            var bannerUrl = GetStr(mediaEl, "bannerImage");

            string? imdbId = null;
            string? tmdbId = null;
            string? tvdbId = null;
            int? aniZipSeason = null;
            var episodes = new Dictionary<int, EnrichedEpisodeMeta>();

            if (alId > 0)
            {
                (imdbId, tmdbId, tvdbId, var zipPoster, var zipBanner, aniZipSeason) = await FetchAniZipAsync(httpClient, alId, episodes, logger, cancellationToken).ConfigureAwait(false);
                posterUrl ??= zipPoster;
                bannerUrl ??= zipBanner;
            }

            imdbId ??= nfoHints?.ImdbId;
            tmdbId ??= nfoHints?.TmdbId;
            tvdbId ??= nfoHints?.TvdbId;

            // ani.zip's crowdsourced themoviedb_id can occasionally map to an unrelated show (e.g. 248947 -> Jazz for Two);
            // for TV series, prefer TVDB + IMDb when both are available unless tmdbId came from an existing NFO.
            if (!isMovie && !expectMovie && !string.IsNullOrWhiteSpace(tvdbId) && !string.IsNullOrWhiteSpace(imdbId) &&
                string.IsNullOrWhiteSpace(nfoHints?.TmdbId))
            {
                tmdbId = null;
            }

            if ((string.IsNullOrWhiteSpace(plot) || ConsumetTitleResolver.LooksLikeRomaji(title, romajiTitle)) && malId is > 0)
            {
                var (jikanTitleEn, jikanPlot) = await ConsumetEpisodeFallbackEnricher.TryFetchJikanMetaAsync(httpClient, malId.Value, logger, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(jikanTitleEn))
                {
                    title = ConsumetTitleResolver.SelectPreferredTitle(
                        canonicalFolderTitle: null,
                        localizedTmdbTitle: null,
                        anilistEnglish: enTitle,
                        jikanEnglish: jikanTitleEn,
                        parentEnglish: parentTitle,
                        romaji: romajiTitle,
                        fallback: title);
                }

                if (string.IsNullOrWhiteSpace(plot) && !string.IsNullOrWhiteSpace(jikanPlot))
                {
                    plot = CleanDescription(jikanPlot);
                }
            }

            if (!isMovie && !expectMovie)
            {
                if (targetSeason > 1 && aniZipSeason == 1)
                {
                    episodes.Clear();
                }

                await ConsumetEpisodeFallbackEnricher.EnrichMissingEpisodesAsync(
                    httpClient,
                    episodes,
                    targetSeason > 1 ? targetSeason : (aniZipSeason ?? 1),
                    title ?? cleanTitle,
                    nfoHints,
                    tvdbId,
                    imdbId,
                    malId,
                    logger,
                    cancellationToken).ConfigureAwait(false);
            }

            var result = new EnrichedSeriesMeta(
                title!,
                romajiTitle,
                plot,
                studio,
                rating,
                genres,
                posterUrl,
                bannerUrl,
                imdbId,
                tmdbId,
                tvdbId,
                episodes,
                isMovie,
                alFormat,
                parentTitle,
                aniZipSeason,
                malId,
                releaseYear,
                runtimeMinutes);
            SeriesCache[cacheKey] = (DateTime.UtcNow, result);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "AniList/ani.zip enrichment failed for {Title}", searchTitle);
            return null;
        }
    }

}
