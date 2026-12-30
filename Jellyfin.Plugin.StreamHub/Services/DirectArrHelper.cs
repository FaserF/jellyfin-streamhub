using System.Globalization;
using System.Security;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Integrates Direct Anime (AniList + HiAnime/AnimeGG/AnimeHeaven) and Direct Movies/TV (TMDB + 7-source FilmSources)
/// with StreamHub's Newznab indexer, SABnzbd download emulation, and Seerr request fulfillment.
/// </summary>
internal static partial class DirectArrHelper
{
    public static string BuildSignedDirectAnimeUrl(PluginConfiguration config, int aniListId, decimal episodeNumber, string? publicBaseOverride = null)
    {
        var pubBase = !string.IsNullOrWhiteSpace(publicBaseOverride) ? publicBaseOverride.TrimEnd('/') : ResolvePublicBase(config);
        var epStr = episodeNumber.ToString(CultureInfo.InvariantCulture);
        var idStr = aniListId.ToString(CultureInfo.InvariantCulture);
        var path = $"/StreamHub/DirectStream/anime?aniListId={aniListId}&ep={Uri.EscapeDataString(epStr)}";
        var sig = MovieTvController.CreatePermanentSignature(config, "direct-anime", epStr, idStr);
        return $"{pubBase}{path}&exp=0&sig={sig}";
    }

    public static string BuildSignedDirectFilmUrl(PluginConfiguration config, int tmdbId, bool isMovie, int season, int episodeNumber, string? publicBaseOverride = null)
    {
        var pubBase = !string.IsNullOrWhiteSpace(publicBaseOverride) ? publicBaseOverride.TrimEnd('/') : ResolvePublicBase(config);
        var kind = isMovie ? "movie" : "tv";
        var epKey = isMovie ? "movie" : $"{season}:{episodeNumber}";
        var idStr = tmdbId.ToString(CultureInfo.InvariantCulture);
        var path = $"/StreamHub/DirectStream/film?tmdbId={tmdbId}&kind={kind}&season={season}&ep={episodeNumber}";
        var sig = MovieTvController.CreatePermanentSignature(config, "direct-film", epKey, idStr);
        return $"{pubBase}{path}&exp=0&sig={sig}";
    }

    public static async Task<List<XElement>> SearchDirectNewznabItemsAsync(
        bool isMovie,
        string resolvedQuery,
        string? tvdbId,
        string? imdbId,
        string? tmdbId,
        int? season,
        int? episode,
        string requestBaseUrl,
        string apiKey,
        PluginConfiguration config,
        AniListCatalog? aniList,
        TmdbCatalog? tmdb,
        Func<string, string, string, string, int, int, string?, string?, string?, XElement> buildRssItem,
        ILogger logger,
        CancellationToken cancellationToken,
        SourceRegistry? animeSources = null)
    {
        var results = new List<XElement>();
        if (!config.Streaming.EnableStreamingChannels)
        {
            return results;
        }

        var baseTrimmed = requestBaseUrl.TrimEnd('/');
        var anyAnimeProviderEnabled = SourceRegistry.AnyEnabled
            || SourceRegistry.Order.Any(id => SourceRegistry.IsEnabledForSeerr(id, config.Streaming));
        if (!isMovie && anyAnimeProviderEnabled && aniList is not null && !string.IsNullOrWhiteSpace(resolvedQuery))
        {
            try
            {
                var page = await aniList.BrowseAsync("search", 1, cancellationToken, resolvedQuery).ConfigureAwait(false);
                var sNum = season ?? 1;
                var candidateList = page.Items.ToList();
                var ranked = RankAndFilterSeasonCandidates(candidateList, resolvedQuery, sNum);
                if (sNum > 1 && !ranked.Any(a => TryExtractExplicitSeason(a.Title) == sNum))
                {
                    var seasonPage = await aniList.BrowseAsync("search", 1, cancellationToken, $"{resolvedQuery} Season {sNum}").ConfigureAwait(false);
                    var seenIds = candidateList.Select(a => a.Id).ToHashSet();
                    foreach (var extra in seasonPage.Items)
                    {
                        if (seenIds.Add(extra.Id))
                        {
                            candidateList.Add(extra);
                        }
                    }

                    ranked = RankAndFilterSeasonCandidates(candidateList, resolvedQuery, sNum);
                }

                var excludedTokens = ParseExcludedTokens(config.ConsumetExcludedShows);
                foreach (var a in ranked)
                {
                    var idStr = a.Id.ToString(CultureInfo.InvariantCulture);
                    if (IsExcludedDirectAnime(a, idStr, sNum, minYear: 0, excludedTokens))
                    {
                        logger.LogDebug("DirectArrHelper: skipping excluded/invalid candidate '{Title}' (AniList {Id}, year={Year}, season={Season})", a.Title, idStr, a.Year, sNum);
                        continue;
                    }

                    if (!IsTitleMatch(resolvedQuery, a.Title))
                    {
                        logger.LogDebug("DirectArrHelper: skipping mismatched AniList candidate '{Candidate}' for query '{Query}' (AniList {Id})", a.Title, resolvedQuery, idStr);
                        continue;
                    }

                    var epNum = episode ?? 1;
                    var hasDub = await HasVerifiedDubAsync(a, epNum, animeSources, logger, cancellationToken).ConfigureAwait(false);
                    if (!episode.HasValue)
                    {
                        var packToken = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
                            "direct-anime", "anilist", idStr, a.Title, "0", sNum, 0, tmdbId, tvdbId, imdbId, false));
                        var packTitle = BuildDirectAnimeReleaseTitle(a.Title, sNum, 0, hasDub, isPack: true);
                        var packUrl = $"{baseTrimmed}/StreamHub/Newznab?t=get&id={Uri.EscapeDataString(packToken)}&apikey={Uri.EscapeDataString(apiKey)}";
                        results.Add(buildRssItem(packTitle, packUrl, packToken, "5070", sNum, 1, tvdbId, imdbId, tmdbId));
                    }

                    var token = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
                        "direct-anime", "anilist", idStr, a.Title, epNum.ToString(CultureInfo.InvariantCulture), sNum, epNum, tmdbId, tvdbId, imdbId, false));
                    var releaseTitle = BuildDirectAnimeReleaseTitle(a.Title, sNum, epNum, hasDub, isPack: false);
                    var downloadUrl = $"{baseTrimmed}/StreamHub/Newznab?t=get&id={Uri.EscapeDataString(token)}&apikey={Uri.EscapeDataString(apiKey)}";
                    results.Add(buildRssItem(releaseTitle, downloadUrl, token, "5070", sNum, epNum, tvdbId, imdbId, tmdbId));
                    if (results.Count >= 6)
                    {
                        break;
                    }
                }
            }
            catch (RateLimitedException ex)
            {
                logger.LogDebug("Direct Anime Newznab search paused for '{Query}': {Reason}", LogSanitizer.Sanitize(resolvedQuery), LogSanitizer.Sanitize(ex.Message));
            }
            catch (SourceStatusException ex) when (ex.Message.Contains("403", StringComparison.Ordinal))
            {
                logger.LogDebug("Direct Anime Newznab search skipped for '{Query}' due to AniList HTTP 403 cooldown.", LogSanitizer.Sanitize(resolvedQuery));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Direct Anime Newznab search failed for '{Query}'", LogSanitizer.Sanitize(resolvedQuery));
            }
        }

        if (FilmChannel.IsAvailable && tmdb is not null)
        {
            try
            {
                var targetKind = isMovie ? FilmKind.Movie : FilmKind.Tv;
                var candidates = new List<Film>();
                if (int.TryParse(tmdbId, out var numericTmdbId) && numericTmdbId > 0)
                {
                    try
                    {
                        candidates.Add(await tmdb.GetAsync(targetKind, numericTmdbId, cancellationToken).ConfigureAwait(false));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogDebug(ex, "Direct TMDB ID lookup failed for {TmdbId}", numericTmdbId);
                    }
                }

                if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(resolvedQuery))
                {
                    var page = await tmdb.BrowseAsync("search", 1, cancellationToken, resolvedQuery).ConfigureAwait(false);
                    candidates.AddRange(page.Items.Where(x => x.Kind == targetKind).Take(3));
                }

                var sNum = season ?? 1;
                var epNum = episode ?? 1;
                var cat = isMovie ? "2040" : "5040";
                foreach (var f in candidates)
                {
                    var idStr = f.Id.ToString(CultureInfo.InvariantCulture);
                    var token = NewznabIndexerService.EncodeToken(new NzbPayloadToken(
                        "direct-film", "tmdb", idStr, f.Title, idStr, sNum, epNum, idStr, tvdbId, imdbId, isMovie));
                    var yearSuffix = f.Year.HasValue ? $" ({f.Year.Value})" : string.Empty;
                    var epPart = isMovie ? string.Empty : $" - S{sNum:D2}E{epNum:D2}";
                    var releaseTitle = $"[StreamHub-Direct] {SanitizeTitle(f.Title)}{yearSuffix}{epPart} [1080p][WEB-DL][STRM][Multi-Sub]";
                    var downloadUrl = $"{baseTrimmed}/StreamHub/Newznab?t=get&id={Uri.EscapeDataString(token)}&apikey={Uri.EscapeDataString(apiKey)}";
                    results.Add(buildRssItem(releaseTitle, downloadUrl, token, cat, sNum, epNum, tvdbId, imdbId, idStr));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Direct Film Newznab search failed for '{Query}'", LogSanitizer.Sanitize(resolvedQuery));
            }
        }

        return results;
    }

    private static readonly System.Text.RegularExpressions.Regex SpecialOrOvaTitleRegex = new(
        @"\b(?:OVA|OAD|Specials?|Jump\s+Festa|Recap|Picture\s+Drama|Meeting\s+Time|Playback|Play\s+Back|Digest|PV|Trailer)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static HashSet<string> ParseExcludedTokens(string? excludedCsv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(excludedCsv))
        {
            return set;
        }

        foreach (var raw in Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(excludedCsv))
        {
            set.Add(raw);
            var norm = NormalizeForMatch(raw);
            if (!string.IsNullOrWhiteSpace(norm))
            {
                set.Add(norm);
            }
        }

        return set;
    }

    internal static bool IsExcludedDirectAnime(
        Anime anime,
        string aniListIdStr,
        int season,
        int minYear,
        IReadOnlySet<string> excludedTokens)
    {
        if (excludedTokens.Count > 0)
        {
            if (excludedTokens.Contains(aniListIdStr))
            {
                return true;
            }

            var normTitle = NormalizeForMatch(anime.Title);
            if (!string.IsNullOrWhiteSpace(normTitle))
            {
                foreach (var token in excludedTokens)
                {
                    var normTok = NormalizeForMatch(token);
                    if (normTok.Length >= 4 && (normTitle.Equals(normTok, StringComparison.OrdinalIgnoreCase) || normTitle.Contains(normTok, StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }
            }
        }

        if (minYear > 0 && anime.Year.HasValue && anime.Year.Value > 0 && anime.Year.Value < minYear)
        {
            return true;
        }

        if (season >= 1 && !string.IsNullOrWhiteSpace(anime.Title) && SpecialOrOvaTitleRegex.IsMatch(anime.Title))
        {
            return true;
        }

        return false;
    }

    private static string NormalizeForMatch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var chars = input.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray();
        return new string(chars);
    }

    private static readonly HashSet<string> TitleStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "into", "that", "this", "season", "part"
    };

    /// <summary>
    /// Validates that an external anime search candidate meaningfully matches the requested title
    /// (preventing false grabs such as matching an unrelated series via AniList search fallbacks).
    /// </summary>
    internal static bool IsTitleMatch(string? query, string? candidateTitle)
    {
        var qNorm = NormalizeForMatch(query);
        var cNorm = NormalizeForMatch(candidateTitle);
        if (string.IsNullOrEmpty(qNorm) || string.IsNullOrEmpty(cNorm))
        {
            return false;
        }

        if (cNorm == qNorm || cNorm.Contains(qNorm, StringComparison.Ordinal) || qNorm.Contains(cNorm, StringComparison.Ordinal))
        {
            return true;
        }

        static string[] Tokenize(string s) =>
            System.Text.RegularExpressions.Regex.Split(s.ToLowerInvariant(), @"[^a-z0-9]+")
                .Where(t => t.Length >= 2 && !TitleStopWords.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var qTokens = Tokenize(query!);
        var cTokens = Tokenize(candidateTitle!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (qTokens.Length == 0 || cTokens.Count == 0)
        {
            return false;
        }

        var matched = qTokens.Count(t => cTokens.Contains(t));
        if (qTokens.Length == 1)
        {
            return matched == 1;
        }

        return matched >= (qTokens.Length + 1) / 2;
    }

    public static async Task<(string TargetDir, int EpisodesWritten)> FulfillDirectAnimeAsync(
        int aniListId,
        string fallbackTitle,
        int season,
        int? specificEpisode,
        string storageRoot,
        AniListCatalog aniList,
        SourceRegistry sourceRegistry,
        PluginConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken,
        string? tmdbId = null,
        string? tvdbId = null)
    {
        var anime = await aniList.GetAsync(aniListId, cancellationToken).ConfigureAwait(false);
        var title = string.IsNullOrWhiteSpace(anime.Title) ? fallbackTitle : anime.Title;
        var excludedTokens = Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        if (Providers.Consumet.ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, title, fallbackTitle, aniListId.ToString(CultureInfo.InvariantCulture)))
        {
            logger.LogInformation("Skipping excluded DirectAnime fulfillment for {Title} (AniList {AniListId}).", LogSanitizer.Sanitize(title), aniListId);
            return (string.Empty, 0);
        }

        var safeTitle = SanitizePath(title);
        var tvRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config);
        var existingCanonical = CanonicalTvRootHelper.FindCanonicalSeriesDir(
            tvRoots,
            new CanonicalTvRootHelper.SeriesIds(tmdbId, tvdbId, null, aniListId.ToString(CultureInfo.InvariantCulture)),
            title,
            anime.Year);
        var tvRoot = AnimeStorageLinker.ResolveTvStorageRoot(storageRoot);
        var showDir = existingCanonical ?? Path.Combine(tvRoot, safeTitle);
        var seasonDir = Path.Combine(showDir, $"Season {Math.Max(1, season):D2}");
        Directory.CreateDirectory(seasonDir);

        var tvshowNfo = Path.Combine(showDir, "tvshow.nfo");
        if (!File.Exists(tvshowNfo))
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>");
            sb.AppendLine("<tvshow>");
            sb.AppendLine($"  <title>{SecurityElement.Escape(title)}</title>");
            sb.AppendLine($"  <anilistid>{aniListId}</anilistid>");
            if (!string.IsNullOrWhiteSpace(tmdbId))
            {
                sb.AppendLine($"  <tmdbid>{SecurityElement.Escape(tmdbId.Trim())}</tmdbid>");
            }

            if (!string.IsNullOrWhiteSpace(tvdbId))
            {
                sb.AppendLine($"  <tvdbid>{SecurityElement.Escape(tvdbId.Trim())}</tvdbid>");
            }

            sb.AppendLine("</tvshow>");
            await File.WriteAllTextAsync(tvshowNfo, sb.ToString(), cancellationToken).ConfigureAwait(false);
        }

        var written = 0;
        var episodeNumbers = new List<decimal>();
        if (specificEpisode is > 0)
        {
            episodeNumbers.Add(specificEpisode.Value);
        }
        else
        {
            var matches = await sourceRegistry.SearchAsync(anime, cancellationToken).ConfigureAwait(false);
            foreach (var m in matches)
            {
                if (m.Titles.Count == 0)
                {
                    continue;
                }

                try
                {
                    var sourceKey = SourceRegistry.Key(m.Id, m.Titles[0].Id);
                    var eps = await sourceRegistry.EpisodesAsync(sourceKey, anime, cancellationToken).ConfigureAwait(false);
                    if (eps.Count > 0)
                    {
                        episodeNumbers.AddRange(eps.Select(e => e.Number).Distinct().OrderBy(n => n));
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Episode listing failed for {Site} during fulfillment", m.Id);
                }
            }

            if (episodeNumbers.Count == 0 && anime.AvailableEpisodes is > 0)
            {
                for (var i = 1; i <= anime.AvailableEpisodes.Value; i++)
                {
                    episodeNumbers.Add(i);
                }
            }
        }

        foreach (var epNum in episodeNumbers)
        {
            var epLabel = epNum % 1 == 0
                ? $"E{((int)epNum):D2}"
                : $"E{epNum.ToString("00.#", CultureInfo.InvariantCulture)}";
            var strmPath = Path.Combine(seasonDir, $"{safeTitle} - S{Math.Max(1, season):D2}{epLabel}.strm");
            var streamUrl = BuildSignedDirectAnimeUrl(config, aniListId, epNum);
            await File.WriteAllTextAsync(strmPath, streamUrl, cancellationToken).ConfigureAwait(false);
            written++;
        }

        return (seasonDir, written);
    }

    public static async Task<string> FulfillDirectFilmAsync(
        NzbPayloadToken payload,
        TmdbCatalog? tmdb,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var tmdbId = int.TryParse(payload.ShowSlug, out var parsed) ? parsed : 0;
        var title = payload.ShowTitle;
        int? year = null;
        if (tmdb is not null && tmdbId > 0)
        {
            try
            {
                var film = await tmdb.GetAsync(payload.IsMovie ? FilmKind.Movie : FilmKind.Tv, tmdbId, cancellationToken).ConfigureAwait(false);
                title = string.IsNullOrWhiteSpace(film.Title) ? title : film.Title;
                year = film.Year;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }

        var safeTitle = SanitizePath(year.HasValue && payload.IsMovie ? $"{title} ({year.Value})" : title);
        string targetDir;
        string strmFile;
        if (payload.IsMovie)
        {
            var moviesRoot = string.IsNullOrWhiteSpace(config.MoviesStoragePath) ? "/data/streams/movies" : config.MoviesStoragePath;
            targetDir = Path.Combine(moviesRoot, safeTitle);
            Directory.CreateDirectory(targetDir);
            strmFile = Path.Combine(targetDir, $"{safeTitle}.strm");
            var nfoPath = Path.Combine(targetDir, $"{safeTitle}.nfo");
            if (!File.Exists(nfoPath))
            {
                var nfo = $"<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<movie>\n  <title>{SecurityElement.Escape(title)}</title>\n  <tmdbid>{tmdbId}</tmdbid>\n</movie>\n";
                await File.WriteAllTextAsync(nfoPath, nfo, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var tvRoot = string.IsNullOrWhiteSpace(config.TvStoragePath) ? "/data/streams/tv" : config.TvStoragePath;
            var showDir = Path.Combine(tvRoot, safeTitle);
            targetDir = Path.Combine(showDir, $"Season {Math.Max(1, payload.Season):D2}");
            Directory.CreateDirectory(targetDir);
            strmFile = Path.Combine(targetDir, $"{safeTitle} - S{Math.Max(1, payload.Season):D2}E{Math.Max(1, payload.Episode):D2}.strm");
        }

        var url = BuildSignedDirectFilmUrl(config, tmdbId, payload.IsMovie, payload.Season, payload.Episode);
        await File.WriteAllTextAsync(strmFile, url, cancellationToken).ConfigureAwait(false);
        return targetDir;
    }

    private static string ResolvePublicBase(PluginConfiguration config)
    {
        var pubBase = (config.PublicServerUrl ?? string.Empty).TrimEnd('/');
        if (!string.IsNullOrEmpty(pubBase))
        {
            return pubBase;
        }

        var newsletterUrl = (config.NewsletterJellyfinUrl ?? string.Empty).TrimEnd('/');
        if (!string.IsNullOrEmpty(newsletterUrl))
        {
            return newsletterUrl;
        }

        var envUrl = (Environment.GetEnvironmentVariable("JELLYFIN_PublishedServerUrl") ?? string.Empty).TrimEnd('/');
        return string.IsNullOrEmpty(envUrl) ? "http://127.0.0.1:8096" : envUrl;
    }

    private static string SanitizeTitle(string raw) =>
        string.IsNullOrWhiteSpace(raw) ? "Unknown" : raw.Replace("[", "(").Replace("]", ")").Trim();

    private static string SanitizePath(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }
}
