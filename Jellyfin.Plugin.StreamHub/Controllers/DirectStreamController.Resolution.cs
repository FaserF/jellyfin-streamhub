using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Controllers;

public sealed partial class DirectStreamController
{
    private async Task<(ResolvedVideo? Video, string? SiteId, string? EpisodeKey, double? ProbedDurationSec)> TryResolveEpisodeAcrossSourcesAsync(
        Anime anime,
        decimal ep,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? excludedSiteIds = null,
        int? expectedDurationSeconds = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetCts.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = budgetCts.Token;

        IReadOnlyList<SourceMatches> rawMatches;
        try
        {
            rawMatches = await animeSources.SearchAsync(anime, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("DirectStream source search timed out after {ElapsedMs}ms for {Title} (AniList {Id}) ep {Ep}", sw.ElapsedMilliseconds, anime.Title, anime.Id, ep);
            return (null, null, null, null);
        }

        var siteMatches = rawMatches
            .Where(m => excludedSiteIds is null || !excludedSiteIds.Contains(m.Id))
            .OrderBy(m => animeSources.Health.Usable(m.Id) ? 0 : 1)
            .ThenBy(m => WatermarkPolicyHelper.WatermarkRank(m.Id, Config))
            .ThenBy(m => animeSources.Health.Typical(m.Id) ?? double.MaxValue)
            .ToArray();
        (ResolvedVideo Video, string SiteId, string EpisodeKey, double? ProbedDurationSec)? watermarkedFallback = null;
        foreach (var match in siteMatches)
        {
            if (ct.IsCancellationRequested) break;
            if (match.Titles.Count == 0) continue;

            // Prefer exact title matches first; try at most 1 non-exact fallback to avoid stalling on search noise.
            var orderedTitles = match.Titles
                .OrderByDescending(t => SourceRegistry.IsExact(t, anime))
                .Take(2);
            foreach (var candidateTitle in orderedTitles)
            {
                if (ct.IsCancellationRequested) break;
                using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                sourceCts.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    var sourceKey = SourceRegistry.Key(match.Id, candidateTitle.Id);
                    var eps = await animeSources.EpisodesAsync(sourceKey, anime, sourceCts.Token).ConfigureAwait(false);
                    var target = eps.FirstOrDefault(e => e.Number == ep) ?? eps.FirstOrDefault(e => Math.Truncate(e.Number) == Math.Truncate(ep));
                    if (target is null) continue;

                    var epKey = SourceRegistry.Key(match.Id, target.Id);
                    var playback = await animeSources.ResolveWithFallbackAsync(anime, target.Number, epKey, sourceCts.Token).ConfigureAwait(false);
                    var (resolvedSite, _) = SourceRegistry.Split(playback.Key);
                    var resolved = await PickValidDurationVideoAsync(playback.Videos, resolvedSite, anime, ep, expectedDurationSeconds, sourceCts.Token).ConfigureAwait(false);
                    if (resolved is { } picked)
                    {
                        if (WatermarkPolicyHelper.WatermarkRank(resolvedSite, picked.Video.Url, Config) > 0)
                        {
                            logger.LogInformation("Deprioritizing watermarked source {Site} (host {Host}) for {Title} ep {Ep}; checking clean alternatives", resolvedSite, picked.Video.Url?.Host, anime.Title, ep);
                            watermarkedFallback ??= (picked.Video, resolvedSite, playback.Key, picked.ProbedDurationSec);
                            continue;
                        }
                        logger.LogInformation("DirectStream resolved {Title} (AniList {Id}) ep {Ep} via {Site} in {ElapsedMs}ms", anime.Title, anime.Id, ep, resolvedSite, sw.ElapsedMilliseconds);
                        return (picked.Video, resolvedSite, playback.Key, picked.ProbedDurationSec);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Direct anime resolution failed on {Site} ({TitleId}) for {AniListId} ep {Ep} after {ElapsedMs}ms", match.Id, candidateTitle.Id, anime.Id, ep, sw.ElapsedMilliseconds);
                }
            }
        }

        if (watermarkedFallback is { } fallback)
        {
            logger.LogInformation("No clean anime source available for {Title} ep {Ep}; falling back to watermarked source {Site} ({ElapsedMs}ms)", anime.Title, ep, fallback.SiteId, sw.ElapsedMilliseconds);
            return (fallback.Video, fallback.SiteId, fallback.EpisodeKey, fallback.ProbedDurationSec);
        }

        logger.LogWarning("DirectStream could not resolve {Title} (AniList {Id}) ep {Ep} after {ElapsedMs}ms", anime.Title, anime.Id, ep, sw.ElapsedMilliseconds);
        return (null, null, null, null);
    }
}
