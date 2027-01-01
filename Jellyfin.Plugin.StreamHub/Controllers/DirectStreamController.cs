using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Misc;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

/// <summary>
/// Signed playback endpoint for .strm files generated from Direct Anime and Direct Movies/TV providers.
/// </summary>
[ApiController]
[Route("StreamHub/DirectStream")]
public sealed partial class DirectStreamController(
    AniListCatalog aniList,
    SourceRegistry animeSources,
    TmdbCatalog tmdb,
    FilmSources filmSources,
    StreamRelay relay,
    IEnumerable<IMiscVideoProvider> miscProviders,
    ConsumetDynamicDirectResolver dynamicDirectResolver,
    ILogger<DirectStreamController> logger) : ControllerBase
{
    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    [HttpGet("anime")]
    [HttpHead("anime")]
    [AllowAnonymous]
    public async Task<IActionResult> StreamAnimeAsync(
        [FromQuery] int aniListId,
        [FromQuery] decimal ep = 1,
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "",
        CancellationToken cancellationToken = default)
    {
        var epStr = ep.ToString(CultureInfo.InvariantCulture);
        if (aniListId <= 0 || !MovieTvController.VerifySignature(Config, "direct-anime", epStr, aniListId.ToString(CultureInfo.InvariantCulture), exp, sig))
        {
            return StatusCode(StatusCodes.Status401Unauthorized, "Unauthorized: invalid or expired stream signature.");
        }

        if (!Config.Streaming.EnableStreamingChannels || !SourceRegistry.AnyEnabled)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Direct Anime sources are disabled.");
        }

        var preferEng = string.Equals(Config.ConsumetPreferredAudio, "dub", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Config.ConsumetPreferredAudio, "en", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Config.RecommendationDefaultLanguage, "en_dub", StringComparison.OrdinalIgnoreCase);
        var cacheKey = $"anime_{aniListId}_{epStr}_{(preferEng ? "dub" : "sub")}_v2";

        var nextPrefetchCallback = Config.EnableNextEpisodePrefetch
            ? () => PrefetchNextDirectAnimeEpisodeAsync(aniListId, ep + 1, preferEng)
            : (Func<Task>?)null;

        var expectedDurationSec = aniList.Cached(aniListId)?.Duration is > 0
            ? aniList.Cached(aniListId)!.Duration!.Value * 60
            : (int?)null;
        var cachedResult = await TryServeCachedOrHeadAsync(cacheKey, cancellationToken, nextPrefetchCallback, expectedDurationSec).ConfigureAwait(false);
        if (cachedResult is not null)
        {
            return cachedResult;
        }

        Anime resolvedAnime;
        try
        {
            resolvedAnime = await aniList.GetAsync(aniListId, cancellationToken).ConfigureAwait(false);
        }
        catch (RateLimitedException ex)
        {
            var cachedAnime = aniList.Cached(aniListId);
            if (cachedAnime is null)
            {
                return UpstreamRateLimited(ex, $"anime:{aniListId}:ep{ep}");
            }

            resolvedAnime = cachedAnime;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or TimeoutException or OperationCanceledException)
        {
            var cachedAnime = aniList.Cached(aniListId);
            if (cachedAnime is null)
            {
                return MapUpstreamError(ex, $"anime:{aniListId}:ep{ep}");
            }

            resolvedAnime = cachedAnime;
        }

        expectedDurationSec = resolvedAnime.Duration is > 0 ? resolvedAnime.Duration.Value * 60 : expectedDurationSec;
        var resolvedEp = ep;
        var (resolved, resolvedSiteId, resolvedEpKey, knownSubDurationSec) = await TryResolveEpisodeAcrossSourcesAsync(resolvedAnime, resolvedEp, cancellationToken, expectedDurationSeconds: expectedDurationSec).ConfigureAwait(false);
        if (resolved is null && !cancellationToken.IsCancellationRequested)
        {
            // Transient upstream misses (common on HiAnime/CDN edge) succeed on an immediate second attempt.
            await Task.Delay(TimeSpan.FromMilliseconds(350), cancellationToken).ConfigureAwait(false);
            (resolved, resolvedSiteId, resolvedEpKey, knownSubDurationSec) = await TryResolveEpisodeAcrossSourcesAsync(resolvedAnime, resolvedEp, cancellationToken, expectedDurationSeconds: expectedDurationSec).ConfigureAwait(false);
        }

        // Automatic split-cour / sequel resolution (e.g. S02E13..E24 stored against Part 1's AniList ID).
        if (resolved is null && !cancellationToken.IsCancellationRequested)
        {
            var currentId = aniListId;
            var remainingEp = ep;
            for (var hop = 0; hop < 4 && resolved is null && !cancellationToken.IsCancellationRequested; hop++)
            {
                try
                {
                    var (sequelId, currentEpisodes) = await aniList.GetSequelAsync(currentId, cancellationToken).ConfigureAwait(false);
                    var count = currentEpisodes is > 0 ? currentEpisodes.Value : 0;
                    if (sequelId is not > 0 || count <= 0 || remainingEp <= count)
                    {
                        break;
                    }

                    remainingEp -= count;
                    currentId = sequelId.Value;
                    resolvedAnime = await aniList.GetAsync(currentId, cancellationToken).ConfigureAwait(false);
                    resolvedEp = remainingEp;
                    logger.LogInformation(
                        "DirectStream split-cour fallback: aniListId={OrigId} ep={OrigEp} -> sequel aniListId={SeqId} ep={SeqEp}",
                        aniListId,
                        ep,
                        currentId,
                        resolvedEp);
                    (resolved, resolvedSiteId, resolvedEpKey, knownSubDurationSec) = await TryResolveEpisodeAcrossSourcesAsync(resolvedAnime, resolvedEp, cancellationToken, expectedDurationSeconds: expectedDurationSec).ConfigureAwait(false);
                }
                catch (RateLimitedException ex)
                {
                    logger.LogWarning("DirectStream sequel lookup rate-limited for {CurrentId}: {Msg}", currentId, ex.Message);
                    break;
                }
                catch (Exception ex) when (ex is ProviderException or HttpRequestException or TimeoutException or OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return StatusCode(499);
                    }

                    logger.LogWarning(ex, "DirectStream sequel hop failed for {CurrentId}", currentId);
                    break;
                }
            }
        }

        if (resolved is null || resolvedSiteId is null || resolvedEpKey is null)
        {
            var consumetFallback = await TryConsumetFallbackAsync(resolvedAnime, resolvedEp, preferEng, cancellationToken, expectedDurationSec).ConfigureAwait(false);
            if (consumetFallback is not null)
            {
                return consumetFallback;
            }

            logger.LogWarning("DirectStream 404: no playable stream found for aniListId={OrigId} (resolved={ResolvedId}) ep={OrigEp} (resolvedEp={ResolvedEp}) across direct sources or Consumet.", aniListId, resolvedAnime.Id, ep, resolvedEp);
            return NotFound("No playable stream found across enabled direct anime sources.");
        }

        var excludedSiteIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var providerAttempt = 0; providerAttempt < 3 && !cancellationToken.IsCancellationRequested; providerAttempt++)
        {
            if (providerAttempt > 0)
            {
                (resolved, resolvedSiteId, resolvedEpKey, knownSubDurationSec) = await TryResolveEpisodeAcrossSourcesAsync(resolvedAnime, resolvedEp, cancellationToken, excludedSiteIds, expectedDurationSec).ConfigureAwait(false);
                if (resolved is null || resolvedSiteId is null || resolvedEpKey is null)
                {
                    break;
                }
            }

            var ticket = relay.Create(
                Guid.Empty,
                resolved,
                ct => animeSources.ResolveAsync(resolvedEpKey, ct),
                () => Config.Streaming.EnableStreamingChannels && SourceRegistry.AnyEnabled);

            Playback? dubTicket = null;
            try
            {
                using var dubCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                dubCts.CancelAfter(TimeSpan.FromSeconds(8));
                var dubPlayback = await animeSources.TryResolveDubAsync(resolvedAnime, resolvedEp, resolvedEpKey, dubCts.Token).ConfigureAwait(false);
                var dubResolved = dubPlayback?.Videos.FirstOrDefault();
                if (dubResolved is not null && dubPlayback is not null)
                {
                    var dubKey = dubPlayback.Key;
                    dubTicket = relay.Create(
                        Guid.Empty,
                        dubResolved,
                        ct => animeSources.ResolveDubAsync(dubKey, ct),
                        () => Config.Streaming.EnableStreamingChannels && SourceRegistry.AnyEnabled);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Direct anime dub resolution skipped for {AniListId} ep {Ep}", resolvedAnime.Id, resolvedEp);
            }

            var serveResult = await ServeCachedOrLiveAsync(
                cacheKey,
                ticket,
                resolved,
                $"anime:{resolvedAnime.Id}:ep{resolvedEp} (req {aniListId}:ep{ep}) via {resolvedSiteId}",
                cancellationToken,
                dubTicket,
                preferEng && dubTicket is not null,
                audioLang: "jpn",
                onAfterCached: nextPrefetchCallback,
                allowFallbackOnEmptyLive: true,
                expectedDurationSeconds: expectedDurationSec,
                knownSubDurationSec: knownSubDurationSec).ConfigureAwait(false);
            if (serveResult is not null)
            {
                return serveResult;
            }

            logger.LogInformation("DirectStream source {Site} produced no playable data for anime:{Id}:ep{Ep}; excluding and trying next provider.", resolvedSiteId, resolvedAnime.Id, resolvedEp);
            excludedSiteIds.Add(resolvedSiteId);
        }

        var liveFallback = await TryConsumetFallbackAsync(resolvedAnime, resolvedEp, preferEng, cancellationToken, expectedDurationSec).ConfigureAwait(false);
        return liveFallback ?? StatusCode(StatusCodes.Status502BadGateway, "All direct anime providers failed to return playable stream data.");
    }

    private async Task PrefetchNextDirectAnimeEpisodeAsync(int aniListId, decimal nextEp, bool preferEng)
    {
        var epStr = nextEp.ToString(CultureInfo.InvariantCulture);
        var nextKey = $"anime_{aniListId}_{epStr}_{(preferEng ? "dub" : "sub")}_v2";
        var nextCachePath = DirectMkvCacheHelper.GetCachePath(nextKey);
        if (System.IO.File.Exists(nextCachePath) || DirectMkvCacheHelper.GetInProgressTask(nextKey) is not null)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var anime = await aniList.GetAsync(aniListId, cts.Token).ConfigureAwait(false);
            var expectedDurSec = anime.Duration is > 0 ? anime.Duration.Value * 60 : (int?)null;
            var (resolved, _, epKey, probedSubDur) = await TryResolveEpisodeAcrossSourcesAsync(anime, nextEp, cts.Token, expectedDurationSeconds: expectedDurSec).ConfigureAwait(false);
            if (resolved is null || epKey is null)
            {
                return;
            }

            var ticket = relay.Create(
                Guid.Empty,
                resolved,
                ct => animeSources.ResolveAsync(epKey, ct),
                () => Config.Streaming.EnableStreamingChannels && SourceRegistry.AnyEnabled);

            Playback? dubTicket = null;
            if (preferEng)
            {
                try
                {
                    var dubPlayback = await animeSources.TryResolveDubAsync(anime, nextEp, epKey, cts.Token).ConfigureAwait(false);
                    var dubResolved = dubPlayback?.Videos.FirstOrDefault();
                    if (dubResolved is not null && dubPlayback is not null)
                    {
                        var dubKey = dubPlayback.Key;
                        dubTicket = relay.Create(
                            Guid.Empty,
                            dubResolved,
                            ct => animeSources.ResolveDubAsync(dubKey, ct),
                            () => Config.Streaming.EnableStreamingChannels && SourceRegistry.AnyEnabled);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Prefetch dub lookup skipped for aniListId={Id} ep={Ep}", aniListId, nextEp);
                }
            }

            var partPath = $"{nextCachePath}.part";
            var decision = dubTicket is not null
                ? await DirectMkvCacheHelper.ResolveDualAudioSyncAsync(ticket, dubTicket, preferEng, $"prefetch:{aniListId}:ep{nextEp}", logger, cts.Token, probedSubDur, expectedDurSec).ConfigureAwait(false)
                : new DirectMkvCacheHelper.DualAudioSyncDecision(UseDubVideo: false, IncludeAltAudio: false, SubDurationSec: probedSubDur, DubDurationSec: null);

            if (!DirectMkvCacheHelper.IsDurationValidForContent(decision.UseDubVideo ? decision.DubDurationSec : decision.SubDurationSec, expectedDurSec))
            {
                logger.LogWarning("Skipping DirectStream prefetch for aniListId={Id} ep={Ep}: short/decoy duration sub={Sub}s dub={Dub}s", aniListId, nextEp, decision.SubDurationSec, decision.DubDurationSec);
                return;
            }

            logger.LogInformation("DirectStream prefetch queued for aniListId={Id} ep={Ep} (key={Key})", aniListId, nextEp, nextKey);
            await DirectMkvCacheHelper.StartOrJoinBackgroundRemux(
                nextKey,
                () => DirectMkvCacheHelper.BuildFfmpegArgs(
                    ticket,
                    resolved,
                    dubTicket,
                    preferEng && dubTicket is not null,
                    "jpn",
                    partPath,
                    isPipe: false,
                    useDubVideo: decision.UseDubVideo,
                    includeAltAudio: decision.IncludeAltAudio),
                logger,
                expectedDurSec).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "DirectStream next-episode prefetch failed for aniListId={Id} ep={Ep}", aniListId, nextEp);
        }
    }

    private async Task<(ResolvedVideo? Video, string? SiteId, string? EpisodeKey, double? ProbedDurationSec)> TryResolveEpisodeAcrossSourcesAsync(
        Anime anime,
        decimal ep,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? excludedSiteIds = null,
        int? expectedDurationSeconds = null)
    {
        var siteMatches = (await animeSources.SearchAsync(anime, cancellationToken).ConfigureAwait(false))
            .Where(m => excludedSiteIds is null || !excludedSiteIds.Contains(m.Id))
            .OrderBy(m => WatermarkPolicyHelper.WatermarkRank(m.Id, Config))
            .ToArray();
        (ResolvedVideo Video, string SiteId, string EpisodeKey, double? ProbedDurationSec)? watermarkedFallback = null;
        foreach (var match in siteMatches)
        {
            if (match.Titles.Count == 0) continue;
            foreach (var candidateTitle in match.Titles)
            {
                try
                {
                    var sourceKey = SourceRegistry.Key(match.Id, candidateTitle.Id);
                    var eps = await animeSources.EpisodesAsync(sourceKey, anime, cancellationToken).ConfigureAwait(false);
                    var target = eps.FirstOrDefault(e => e.Number == ep) ?? eps.FirstOrDefault(e => Math.Truncate(e.Number) == Math.Truncate(ep));
                    if (target is null) continue;

                    var epKey = SourceRegistry.Key(match.Id, target.Id);
                    var playback = await animeSources.ResolveWithFallbackAsync(anime, target.Number, epKey, cancellationToken).ConfigureAwait(false);
                    var (resolvedSite, _) = SourceRegistry.Split(playback.Key);
                    var resolved = await PickValidDurationVideoAsync(playback.Videos, resolvedSite, anime, ep, expectedDurationSeconds, cancellationToken).ConfigureAwait(false);
                    if (resolved is { } picked)
                    {
                        if (WatermarkPolicyHelper.WatermarkRank(resolvedSite, picked.Video.Url, Config) > 0)
                        {
                            logger.LogInformation("Deprioritizing watermarked source {Site} (host {Host}) for {Title} ep {Ep}; checking clean alternatives", resolvedSite, picked.Video.Url?.Host, anime.Title, ep);
                            watermarkedFallback ??= (picked.Video, resolvedSite, playback.Key, picked.ProbedDurationSec);
                            continue;
                        }
                        return (picked.Video, resolvedSite, playback.Key, picked.ProbedDurationSec);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Direct anime resolution failed on {Site} ({TitleId}) for {AniListId} ep {Ep}", match.Id, candidateTitle.Id, anime.Id, ep);
                }
            }
        }

        if (watermarkedFallback is { } fallback)
        {
            logger.LogInformation("No clean anime source available for {Title} ep {Ep}; falling back to watermarked source {Site}", anime.Title, ep, fallback.SiteId);
            return (fallback.Video, fallback.SiteId, fallback.EpisodeKey, fallback.ProbedDurationSec);
        }

        return (null, null, null, null);
    }

    [HttpGet("film")]
    [HttpHead("film")]
    [AllowAnonymous]
    public async Task<IActionResult> StreamFilmAsync(
        [FromQuery] int tmdbId,
        [FromQuery] string kind = "movie",
        [FromQuery] int season = 1,
        [FromQuery] int ep = 1,
        [FromQuery] string? provider = null,
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "",
        CancellationToken cancellationToken = default)
    {
        var filmKind = string.Equals(kind, "tv", StringComparison.OrdinalIgnoreCase) ? FilmKind.Tv : FilmKind.Movie;
        var epKey = filmKind == FilmKind.Movie ? "movie" : $"{season}:{ep}";
        if (tmdbId <= 0 || !MovieTvController.VerifySignature(Config, "direct-film", epKey, tmdbId.ToString(CultureInfo.InvariantCulture), exp, sig))
        {
            return StatusCode(StatusCodes.Status401Unauthorized, "Unauthorized: invalid or expired stream signature.");
        }

        if (!Config.Streaming.EnableStreamingChannels || !FilmChannel.IsAvailable)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Direct Movies/TV channel is disabled or TMDB key is missing.");
        }

        var cacheKey = string.IsNullOrWhiteSpace(provider)
            ? $"film_{tmdbId}_{epKey}"
            : $"film_{provider.Trim().ToLowerInvariant()}_{tmdbId}_{epKey}";
        var isMovie = filmKind == FilmKind.Movie;
        var cachedResult = await TryServeCachedOrHeadAsync(cacheKey, cancellationToken, isMovie: isMovie).ConfigureAwait(false);
        if (cachedResult is not null)
        {
            return cachedResult;
        }

        Film film;
        IReadOnlyList<FilmVersion> versions;
        try
        {
            film = await tmdb.GetAsync(filmKind, tmdbId, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(provider))
            {
                var targetSource = filmSources.Enabled.FirstOrDefault(s => string.Equals(s.Id, provider.Trim(), StringComparison.OrdinalIgnoreCase));
                if (targetSource is null)
                {
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, $"Requested provider '{provider}' is disabled.");
                }

                var videos = await targetSource.ResolveAsync(
                    film,
                    filmKind == FilmKind.Tv ? season : null,
                    filmKind == FilmKind.Tv ? ep : null,
                    cancellationToken).ConfigureAwait(false);
                var (height, h264) = videos.Count > 0
                    ? await filmSources.DescribeAsync(videos[0], cancellationToken).ConfigureAwait(false)
                    : (0, null);
                versions = videos.Count > 0 ? [new FilmVersion(targetSource, videos, height, h264, TimeSpan.Zero)] : [];
            }
            else
            {
                versions = await filmSources.ResolveAllAsync(
                    film,
                    filmKind == FilmKind.Tv ? season : null,
                    filmKind == FilmKind.Tv ? ep : null,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (RateLimitedException ex)
        {
            return UpstreamRateLimited(ex, $"film:{tmdbId}:{epKey}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or TimeoutException or OperationCanceledException)
        {
            return MapUpstreamError(ex, $"film:{tmdbId}:{epKey}");
        }

        var ranked = FilmSources.Rank(versions, FilmSources.MaxHeight, FilmSources.PreferH264);
        var resolved = ranked.SelectMany(v => v.Videos).FirstOrDefault();
        if (resolved is null)
        {
            return NotFound("No playable stream found across enabled direct film sources.");
        }

        var ticket = relay.Create(
            Guid.Empty,
            resolved,
            async ct => (await filmSources.ResolveAllAsync(film, filmKind == FilmKind.Tv ? season : null, filmKind == FilmKind.Tv ? ep : null, ct).ConfigureAwait(false)).SelectMany(v => v.Videos).ToArray(),
            () => Config.Streaming.EnableStreamingChannels && FilmChannel.IsAvailable,
            filmQuality: true);
        var expectedFilmDurSec = film.Runtime is > 0 ? film.Runtime.Value * 60 : (int?)null;
        return (await ServeCachedOrLiveAsync(cacheKey, ticket, resolved, $"film:{tmdbId}:{epKey}", cancellationToken, expectedDurationSeconds: expectedFilmDurSec, isMovie: isMovie).ConfigureAwait(false)) ?? new EmptyResult();
    }

}
