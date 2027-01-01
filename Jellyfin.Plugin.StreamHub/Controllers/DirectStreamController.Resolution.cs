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
}
