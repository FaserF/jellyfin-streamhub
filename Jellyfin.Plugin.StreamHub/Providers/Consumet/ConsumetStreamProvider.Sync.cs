using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

public partial class ConsumetStreamProvider
{
    private sealed record SyncShowContext(
        PluginConfiguration Config,
        SyncContext Context,
        string BaseUrl,
        string Provider,
        string TargetBaseDir,
        string ResolvedTvRootGlobal,
        (Dictionary<string, string> Exact, Dictionary<string, string> Tokens) TvDirIndex,
        HashSet<string> SubscribedSet,
        IReadOnlyList<string> ExcludedTokens,
        bool IsLocalProxy);

    private async Task<int> SyncSingleShowAsync(string showSlug, int i, SyncShowContext sc, CancellationToken cancellationToken)
    {
        var config = sc.Config;
        var context = sc.Context;
        var baseUrl = sc.BaseUrl;
        var provider = sc.Provider;
        var targetBaseDir = sc.TargetBaseDir;
        var tvDirIndex = sc.TvDirIndex;
        var subscribedSet = sc.SubscribedSet;
        var isLocalProxy = sc.IsLocalProxy;
        var totalSynced = 0;

                cancellationToken.ThrowIfCancellationRequested();
                if (config.EnableOnePace && System.Text.RegularExpressions.Regex.IsMatch(showSlug, @"^one-piece-\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    return totalSynced;
                }

                // Universal trending filter: skip obscure unsubscribed entries with random hex-ID suffixes (e.g. "*-b0061", "*-b0061-1234", "*-75efc")
                if (!subscribedSet.Contains(showSlug) &&
                    System.Text.RegularExpressions.Regex.IsMatch(showSlug, @"-[0-9a-f]{5}(?:-\d+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    return totalSynced;
                }

                // Permanent blocklist filter (always enforced, even if previously subscribed)
                var excludedTokens = sc.ExcludedTokens;
                if (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, showSlug))
                {
                    _logger.LogInformation("Skipping excluded show slug {Slug} (matched ConsumetExcludedShows).", LogSanitizer.Sanitize(showSlug));
                    return totalSynced;
                }

                // Companion "picture drama"/"recap" entries are side material of an existing series and must never
                // be synced as its own multi-episode show or dumped into Season 00 (e.g. Arifureta picture drama).
                if (!subscribedSet.Contains(showSlug) &&
                    (showSlug.Contains("picture-drama", StringComparison.OrdinalIgnoreCase) ||
                     showSlug.Contains("recap", StringComparison.OrdinalIgnoreCase) ||
                     showSlug.Contains("how-to-get-stronger", StringComparison.OrdinalIgnoreCase)))
                {
                    _logger.LogInformation("Skipping companion special slug {Slug} (picture drama/recap companion).", LogSanitizer.Sanitize(showSlug));
                    return totalSynced;
                }

                var infoUrl = $"{baseUrl}anime/{provider}/info/{Uri.EscapeDataString(showSlug)}";
                if (!isLocalProxy && i > 0)
                {
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                }

                HttpResponseMessage? response = await SendWithRetryAsync(infoUrl, maxAttempts: 4, cancellationToken).ConfigureAwait(false);

                using (response)
                {
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        _logger.LogInformation("Consumet info returned {Status} for {Slug} at {Url}", response?.StatusCode, LogSanitizer.Sanitize(showSlug), LogSanitizer.Sanitize(infoUrl));
                        return totalSynced;
                    }

                    var contentType = response.Content.Headers.ContentType?.MediaType;
                    if (contentType != null && !contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation("Consumet API at {Url} returned non-JSON content type ({ContentType}). Skipping.", LogSanitizer.Sanitize(infoUrl), LogSanitizer.Sanitize(contentType));
                        return totalSynced;
                    }

                    var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    var info = JsonSerializer.Deserialize<ConsumetAnimeInfo>(json);
                    if (info == null || info.Episodes == null || info.Episodes.Count == 0)
                    {
                        return totalSynced;
                    }

                    if (config.ConsumetMaxSyncEpisodes > 0 && info.Episodes.Count > config.ConsumetMaxSyncEpisodes)
                    {
                        _logger.LogInformation(
                            "Skipping series {Slug} ({Count} episodes > ConsumetMaxSyncEpisodes {Limit})",
                            LogSanitizer.Sanitize(showSlug),
                            info.Episodes.Count,
                            config.ConsumetMaxSyncEpisodes);
                        return totalSynced;
                    }

                    if (!subscribedSet.Contains(showSlug) &&
                        config.ConsumetMaxTrendingEpisodes > 0 &&
                        info.Episodes.Count > config.ConsumetMaxTrendingEpisodes)
                    {
                        _logger.LogInformation(
                            "Skipping oversized trending series {Slug} ({Count} episodes > limit {Limit})",
                            LogSanitizer.Sanitize(showSlug),
                            info.Episodes.Count,
                            config.ConsumetMaxTrendingEpisodes);
                        return totalSynced;
                    }

                    if (config.ConsumetMaxEpisodesPerSeries > 0 && info.Episodes.Count > config.ConsumetMaxEpisodesPerSeries)
                    {
                        info.Episodes = info.Episodes
                            .OrderBy(e => e.Number)
                            .Skip(info.Episodes.Count - config.ConsumetMaxEpisodesPerSeries)
                            .ToList();
                    }

                    var rawShowTitle = StripCrypticHexSuffix(info.GetPrimaryTitle());
                    if (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, rawShowTitle, showSlug) ||
                        (!subscribedSet.Contains(showSlug) &&
                         (IsDismissedByAnyUser(rawShowTitle) ||
                          System.Text.RegularExpressions.Regex.IsMatch(rawShowTitle.Trim(), @"^\d+$"))))
                    {
                        _logger.LogInformation("Skipping excluded/dismissed show {Title} ({Slug}).", LogSanitizer.Sanitize(rawShowTitle), LogSanitizer.Sanitize(showSlug));
                        return totalSynced;
                    }

                    var specialSynced = await AnimeStorageMigration.TrySyncSpecialsToExistingSeriesAsync(
                        _libraryManager,
                        info,
                        rawShowTitle,
                        showSlug,
                        null,
                        (strmPath, epId) => ResolveOrReadEpisodeUrlAsync(strmPath, epId, baseUrl, provider, config.PublicServerUrl, cancellationToken),
                        _logger,
                        cancellationToken,
                        _httpClient).ConfigureAwait(false);
                    if (specialSynced >= 0)
                    {
                        totalSynced += specialSynced;
                        return totalSynced;
                    }

                    if (!subscribedSet.Contains(showSlug) &&
                        (string.Equals(info.Type, "MOVIE", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(info.Type, "OVA", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(info.Type, "SPECIAL", StringComparison.OrdinalIgnoreCase) ||
                         System.Text.RegularExpressions.Regex.IsMatch(showSlug, @"(?:^|-)ova(?:-\d+|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                    {
                        _logger.LogInformation("Skipping non-TV {Type} entry {Title} ({Slug}) without matching parent series.", LogSanitizer.Sanitize(info.Type ?? "OVA"), LogSanitizer.Sanitize(rawShowTitle), LogSanitizer.Sanitize(showSlug));
                        return totalSynced;
                    }

                    var tvRoots = new[] { AnimeStorageLinker.ResolveTvStorageRoot(targetBaseDir), targetBaseDir, "/data/tv" };
                    var (showTitle, seasonNumber, episodeOffset, isDynamicSpecial) = AnimeSeasonMapper.ResolveDynamicMapping(rawShowTitle, showSlug, null, tvRoots);
                    if (!isDynamicSpecial && seasonNumber <= 1 && episodeOffset == 0 && info.Episodes.Count <= 4 &&
                        !string.Equals(info.Type, "TV", StringComparison.OrdinalIgnoreCase))
                    {
                        var prefixParent = tvDirIndex.Exact.Values
                            .Select(Path.GetFileName)
                            .OfType<string>()
                            .Where(p => !string.IsNullOrWhiteSpace(p) &&
                                        showTitle.Length > p.Length + 1 &&
                                        showTitle.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(p => p.Length)
                            .FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(prefixParent))
                        {
                            showTitle = prefixParent;
                            seasonNumber = 0;
                            isDynamicSpecial = true;
                        }
                    }
                    var safeTitle = Sanitize(showTitle);
                    var resolvedTvRoot = string.Equals(targetBaseDir, context.StorageRoot, StringComparison.OrdinalIgnoreCase)
                        ? AnimeStorageLinker.ResolveTvStorageRoot(targetBaseDir)
                        : targetBaseDir;
                    var localHygieneRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config);
                    var slugTitle = System.Text.RegularExpressions.Regex.Replace(showSlug, @"-\d+$", string.Empty).Replace('-', ' ').Trim();
                    var probeTvDir = CanonicalTvRootHelper.FindCanonicalSeriesDir(localHygieneRoots, null, showTitle, null)
                        ?? (slugTitle.Length >= 4 && !string.Equals(slugTitle, showTitle, StringComparison.OrdinalIgnoreCase)
                            ? CanonicalTvRootHelper.FindCanonicalSeriesDir(localHygieneRoots, null, slugTitle, null)
                            : null)
                        ?? ResolveShowDir(resolvedTvRoot, safeTitle, tvDirIndex);
                    var moviesRoot = AnimeStorageLinker.ResolveMoviesStorageRoot(context.StorageRoot);
                    var probeMovieDir = ResolveMovieDir(moviesRoot, safeTitle);
                    var canBeMovie = info.Episodes.Count <= 2;
                    var expectMovieHint = canBeMovie && (
                        string.Equals(info.Type, "MOVIE", StringComparison.OrdinalIgnoreCase) ||
                        AnimeStorageMigration.IsMovieHint($"{rawShowTitle} {showSlug}") ||
                        (info.Episodes.Count == 1 && rawShowTitle.Contains("Infinity Castle", StringComparison.OrdinalIgnoreCase)));
                    var nfoHints = ConsumetEpisodeFallbackEnricher.ReadExistingNfoHints(
                        Path.Combine(probeMovieDir, "movie.nfo"),
                        Path.Combine(probeTvDir, "tvshow.nfo"));
                    var needsEnrich = CheckNeedsEnrich(probeTvDir, probeMovieDir, seasonNumber, expectMovieHint);
                    var isSubscribed = subscribedSet.Contains(showSlug);
                    var minYear = config.ConsumetMinYear > 0 ? config.ConsumetMinYear : config.RecommendationMinYear;
                    var requiresYearCheck = minYear > 0;
                    EnrichedSeriesMeta? enriched = (needsEnrich || requiresYearCheck)
                        ? await ConsumetMetadataEnricher.FetchAsync(
                            _httpClient,
                            rawShowTitle,
                            _logger,
                            cancellationToken,
                            expectMovie: expectMovieHint,
                            targetSeason: seasonNumber,
                            nfoHints: nfoHints).ConfigureAwait(false)
                        : null;

                    // Enforce MinYear strictly across auto-trending AND subscribed Consumet sync paths.
                    // Only block unknown years for non-subscribed discovery so valid new-season shows aren't dropped.
                    if (StreamHubPolicyGate.ShouldBlockYear(config, enriched?.Year, isExplicitSeerrRequest: false, blockUnknownYear: !isSubscribed))
                    {
                        _logger.LogInformation(
                            "Skipping show {Title} ({Slug}) due to MinYear {MinYear} (resolved year: {Year}, subscribed: {Subscribed}).",
                            LogSanitizer.Sanitize(rawShowTitle),
                            LogSanitizer.Sanitize(showSlug),
                            minYear,
                            enriched?.Year?.ToString() ?? "unknown",
                            isSubscribed);
                        return totalSynced;
                    }

                    if (enriched != null)
                    {
                        if (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, enriched.Title, enriched.OriginalTitle))
                        {
                            _logger.LogInformation("Skipping excluded enriched show {Title} ({Slug}).", LogSanitizer.Sanitize(enriched.Title), LogSanitizer.Sanitize(showSlug));
                            return totalSynced;
                        }

                        var (dynTitle, dynSeason, dynOffset, dynSpecial) = AnimeSeasonMapper.ResolveDynamicMapping(rawShowTitle, showSlug, enriched, tvRoots);
                        var isMovieEnriched = canBeMovie && (
                            string.Equals(info.Type, "MOVIE", StringComparison.OrdinalIgnoreCase) ||
                            enriched.IsMovie ||
                            AnimeStorageMigration.IsMovieHint($"{rawShowTitle} {showSlug}"));
                        if (isMovieEnriched)
                        {
                            dynSpecial = false;
                            dynSeason = 1;
                            dynTitle = ConsumetTitleResolver.SelectPreferredTitle(
                                canonicalFolderTitle: null,
                                localizedTmdbTitle: null,
                                anilistEnglish: enriched.Title,
                                jikanEnglish: null,
                                parentEnglish: enriched.ParentSeriesTitle,
                                romaji: enriched.OriginalTitle,
                                fallback: rawShowTitle);
                        }
                        else if (dynSpecial && info.Episodes.Count > 6 &&
                            enriched.RuntimeMinutes is not (> 0 and <= 12) &&
                            !rawShowTitle.Contains("OVA", StringComparison.OrdinalIgnoreCase) &&
                            !rawShowTitle.Contains("Special", StringComparison.OrdinalIgnoreCase) &&
                            !rawShowTitle.Contains("Mysticism Class", StringComparison.OrdinalIgnoreCase))
                        {
                            dynSpecial = false;
                            dynSeason = enriched.SequelNumber is >= 2 ? enriched.SequelNumber.Value : 2;
                        }

                        showTitle = StripCrypticHexSuffix(dynTitle);
                        seasonNumber = dynSeason;
                        episodeOffset = dynOffset;
                        isDynamicSpecial = dynSpecial;
                        safeTitle = Sanitize(showTitle);
                        var canonicalDir = CanonicalTvRootHelper.FindCanonicalSeriesDir(
                            localHygieneRoots,
                            new CanonicalTvRootHelper.SeriesIds(enriched.TmdbId, enriched.TvdbId, enriched.ImdbId, null),
                            enriched.Title ?? showTitle,
                            enriched.Year)
                            ?? (slugTitle.Length >= 4
                                ? CanonicalTvRootHelper.FindCanonicalSeriesDir(localHygieneRoots, null, slugTitle, enriched.Year)
                                : null);
                        probeTvDir = canonicalDir ?? ResolveShowDir(resolvedTvRoot, safeTitle, tvDirIndex);
                        probeMovieDir = ResolveMovieDir(moviesRoot, safeTitle);
                        needsEnrich = CheckNeedsEnrich(probeTvDir, probeMovieDir, seasonNumber, isMovieEnriched);
                    }
                    else if (nfoHints is not null)
                    {
                        var canonicalFallback = CanonicalTvRootHelper.FindCanonicalSeriesDir(
                            localHygieneRoots,
                            new CanonicalTvRootHelper.SeriesIds(nfoHints.TmdbId, nfoHints.TvdbId, nfoHints.ImdbId, null),
                            showTitle,
                            nfoHints.Year);
                        if (!string.IsNullOrWhiteSpace(canonicalFallback))
                        {
                            probeTvDir = canonicalFallback;
                        }
                    }

                    var isMovie = canBeMovie && !isDynamicSpecial && (
                        string.Equals(info.Type, "MOVIE", StringComparison.OrdinalIgnoreCase) ||
                        enriched?.IsMovie == true ||
                        Directory.Exists(probeMovieDir) ||
                        File.Exists(Path.Combine(probeMovieDir, "movie.nfo")) ||
                        AnimeStorageMigration.IsMovieHint($"{showTitle} {showSlug}"));
                    if (isMovie)
                    {
                        showTitle = ConsumetTitleResolver.SelectPreferredTitle(
                            canonicalFolderTitle: null,
                            localizedTmdbTitle: null,
                            anilistEnglish: enriched?.Title,
                            jikanEnglish: null,
                            parentEnglish: enriched?.ParentSeriesTitle,
                            romaji: enriched?.OriginalTitle,
                            fallback: rawShowTitle);
                        safeTitle = Sanitize(showTitle);
                        probeMovieDir = ResolveMovieDir(moviesRoot, safeTitle);
                    }

                    var displayShowTitle = !string.IsNullOrWhiteSpace(enriched?.Title) ? enriched.Title : showTitle;
                    if (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, displayShowTitle, showTitle))
                    {
                        _logger.LogInformation("Skipping excluded resolved show {Title} ({Slug}).", LogSanitizer.Sanitize(displayShowTitle), LogSanitizer.Sanitize(showSlug));
                        return totalSynced;
                    }

                    var showPlot = !string.IsNullOrWhiteSpace(enriched?.Plot) ? enriched.Plot : (info.Description ?? string.Empty);
                    var showGenres = enriched?.Genres.Count > 0 ? enriched.Genres : info.Genres;
                    var showPoster = enriched?.PosterUrl ?? info.Image ?? info.Cover;
                    var showBanner = enriched?.BannerUrl;

                    var targetShowDir = isMovie ? probeMovieDir : probeTvDir;
                    var dirGate = AcquireShowDirLock(targetShowDir);
                    await dirGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        if (isMovie && Directory.Exists(probeTvDir))
                        {
                            try
                            {
                                var hasMultiSeason = Directory.EnumerateDirectories(probeTvDir, "Season *")
                                    .Any(sd => !string.Equals(Path.GetFileName(sd), "Season 00", StringComparison.OrdinalIgnoreCase) &&
                                               !string.Equals(Path.GetFileName(sd), "Season 01", StringComparison.OrdinalIgnoreCase));
                                var s1Dir = Path.Combine(probeTvDir, "Season 01");
                                var s1Count = Directory.Exists(s1Dir) ? Directory.GetFiles(s1Dir, "*.strm").Length + Directory.GetFiles(s1Dir, "*.mkv").Length : 0;
                                if (!hasMultiSeason && s1Count <= 1 && !SeerrRequestGuard.IsSubscribedFolder(probeTvDir, config.ConsumetSubscribedShows))
                                {
                                    var tvIds = CanonicalTvRootHelper.ReadSeriesIds(probeTvDir);
                                    Directory.Delete(probeTvDir, true);
                                    SeerrRequestGuard.AppendTombstone(SeerrRequestGuard.ResolveDataDir(), probeTvDir, "movie-duplicate-cleanup", tvIds);
                                    _logger.LogInformation("Removed stale TV duplicate folder for movie {Dir}", probeTvDir);
                                }
                            }
                            catch (IOException)
                            {
                                // Ignore transient lock
                            }
                        }
                        else if (!isMovie && Directory.Exists(probeMovieDir) && info.Episodes.Count > 2 && !SeerrRequestGuard.IsSubscribedFolder(probeMovieDir, config.ConsumetSubscribedShows))
                        {
                            try
                            {
                                var movieIds = CanonicalTvRootHelper.ReadSeriesIds(probeMovieDir);
                                Directory.Delete(probeMovieDir, true);
                                SeerrRequestGuard.AppendTombstone(SeerrRequestGuard.ResolveDataDir(), probeMovieDir, "tv-duplicate-cleanup", movieIds);
                                _logger.LogInformation("Removed stale movie duplicate folder for TV series {Dir}", probeMovieDir);
                            }
                            catch (IOException)
                            {
                                // Ignore transient lock
                            }
                        }
                        var existedBefore = Directory.Exists(targetShowDir);
                        try
                        {
                            Directory.CreateDirectory(targetShowDir);
                        }
                        catch (IOException ex) when (!isMovie && targetShowDir.StartsWith("/data/tv", StringComparison.OrdinalIgnoreCase))
                        {
                            _logger.LogWarning(ex, "FUSE/cloud_pool write error for {Dir}; falling back to local {LocalRoot}", targetShowDir, resolvedTvRoot);
                            targetShowDir = Path.Combine(resolvedTvRoot, safeTitle);
                            existedBefore = Directory.Exists(targetShowDir);
                            Directory.CreateDirectory(targetShowDir);
                        }
                        ConsumetTrendingHelper.UpdateTrendingMarker(targetShowDir, showSlug, subscribedSet.Contains(showSlug), existedBefore);
                        var nfoPath = Path.Combine(targetShowDir, isMovie ? "movie.nfo" : "tvshow.nfo");
                        var existingMainNfoExists = File.Exists(nfoPath);
                        var isLocalTvShadow = !isMovie &&
                            targetShowDir.Replace('\\', '/').Contains("/local/tv/", StringComparison.OrdinalIgnoreCase);
                        var canOverwriteMainNfo = !existingMainNfoExists ||
                            (needsEnrich && seasonNumber == 1 && episodeOffset == 0 && enriched != null &&
                             (!string.IsNullOrWhiteSpace(enriched.Plot) ||
                              !string.IsNullOrWhiteSpace(enriched.TvdbId) ||
                              !string.IsNullOrWhiteSpace(enriched.ImdbId) ||
                              !string.IsNullOrWhiteSpace(enriched.TmdbId)));
                        // Never write an empty-plot romaji AnimeKai stub over a canonical /data/local/tv or /data/tv series dir.
                        var isCanonicalTvTarget = !isMovie &&
                            (isLocalTvShadow || targetShowDir.Replace('\\', '/').StartsWith("/data/tv/", StringComparison.OrdinalIgnoreCase));
                        var folderEnglishTitle = System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(targetShowDir) ?? string.Empty, @"\s*\((?:19|20)\d{2}\)\s*$", string.Empty).Trim();
                        var skipEmptyCanonicalStub = isCanonicalTvTarget && string.IsNullOrWhiteSpace(showPlot) && !string.IsNullOrWhiteSpace(folderEnglishTitle);
                        if (canOverwriteMainNfo && !skipEmptyCanonicalStub)
                        {
                            var nfoShowTitle = isCanonicalTvTarget && !string.IsNullOrWhiteSpace(folderEnglishTitle)
                                ? ConsumetTitleResolver.SelectPreferredTitle(
                                    canonicalFolderTitle: folderEnglishTitle,
                                    localizedTmdbTitle: null,
                                    anilistEnglish: enriched?.Title,
                                    jikanEnglish: null,
                                    parentEnglish: enriched?.ParentSeriesTitle,
                                    romaji: enriched?.OriginalTitle ?? showTitle,
                                    fallback: displayShowTitle)
                                : System.Text.RegularExpressions.Regex.Replace(displayShowTitle, @"\s*\((?:19|20)\d{2}\)\s*$", string.Empty).Trim();
                            var nfoOriginalTitle = System.Text.RegularExpressions.Regex.Replace(enriched?.OriginalTitle ?? showTitle, @"\s*\((?:19|20)\d{2}\)\s*$", string.Empty).Trim();
                            var content = isMovie
                                ? AnimeStorageLinker.BuildMovieNfo(nfoShowTitle, showPlot, nfoOriginalTitle, showGenres, enriched?.Studio, showPoster, enriched?.ImdbId, enriched?.Rating, enriched?.TmdbId, enriched?.Year, enriched?.RuntimeMinutes)
                                : AnimeStorageLinker.BuildTvShowNfo(nfoShowTitle, showPlot, nfoOriginalTitle, showGenres, enriched?.Studio, showPoster, enriched?.TvdbId, enriched?.ImdbId, enriched?.Rating, enriched?.TmdbId, enriched?.Year);
                            await AnimeStorageLinker.WriteIfChangedAsync(nfoPath, content, cancellationToken).ConfigureAwait(false);
                        }

                        await ConsumetMetadataEnricher.DownloadArtworkIfMissingAsync(_httpClient, targetShowDir, showPoster, showBanner, _logger, cancellationToken).ConfigureAwait(false);

                        var ep0Watch = info.Episodes.Count > 0 && (config.EnableMultiVersionFiles || isMovie)
                            ? await ConsumetMetadataEnricher.FetchWatchMetadataAsync(
                                _httpClient,
                                ConsumetMetadataEnricher.BuildConsumetStrmUrl(info.Episodes[0].Id, baseUrl, provider, config.PublicServerUrl),
                                baseUrl,
                                _logger,
                                cancellationToken).ConfigureAwait(false)
                            : null;
                        var hasDub = !string.IsNullOrWhiteSpace(ep0Watch?.DubUrl);

                        if (isMovie)
                        {
                            if (!ConsumetLibraryHygieneHelper.IsWatchPlayable(ep0Watch))
                            {
                                _logger.LogInformation("Skipping unplayable movie {Title} ({Slug}): no playable stream sources returned.", LogSanitizer.Sanitize(showTitle), LogSanitizer.Sanitize(showSlug));
                                if (!existedBefore && !isSubscribed && Directory.Exists(targetShowDir))
                                {
                                    try
                                    {
                                        Directory.Delete(targetShowDir, recursive: true);
                                        SeerrRequestGuard.AppendTombstone(SeerrRequestGuard.ResolveDataDir(), targetShowDir, "unplayable-new-movie", null);
                                    }
                                    catch (IOException) { /* ignore */ }
                                }
                                return totalSynced;
                            }

                            var ep = info.Episodes[0];
                            var strmFile = Path.Combine(targetShowDir, $"{safeTitle}.strm");
                            var streamUrl = await ResolveOrReadEpisodeUrlAsync(strmFile, ep.Id, baseUrl, provider, config.PublicServerUrl, cancellationToken).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(streamUrl))
                            {
                                await ConsumetMetadataEnricher.WriteMultiVersionStrmAsync(targetShowDir, safeTitle, streamUrl, hasDub, cancellationToken).ConfigureAwait(false);
                                ConsumetEpisodeFallbackEnricher.CleanupDuplicateMovieFiles(targetShowDir, safeTitle);
                                totalSynced++;
                            }

                            return totalSynced;
                        }
                        var seasonSynced = await SyncSeasonEpisodesAsync(
                            config, baseUrl, provider, info, enriched, showTitle, displayShowTitle, safeTitle,
                            showPlot, showPoster, seasonNumber, episodeOffset, hasDub, targetShowDir, tvDirIndex, cancellationToken).ConfigureAwait(false);
                        return totalSynced + seasonSynced;
                    }
                    finally
                    {
                        dirGate.Release();
                    }
                }
    }
}
