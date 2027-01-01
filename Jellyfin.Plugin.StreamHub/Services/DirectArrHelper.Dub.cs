using System.Collections.Concurrent;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectArrHelper
{
    private static readonly ConcurrentDictionary<int, (bool HasDub, DateTime ExpiresUtc)> DubAvailabilityCache = new();
    private static readonly TimeSpan DubCacheTtl = TimeSpan.FromHours(6);

    internal static string BuildDirectAnimeReleaseTitle(string title, int season, int episode, bool hasDub, bool isPack = false)
    {
        var safeTitle = SanitizeTitle(title);
        var langTags = hasDub
            ? "[English][Dual-Audio][Multi-Sub]"
            : "[Japanese][Multi-Sub]";
        return isPack
            ? $"[AnimeKai][StreamHub-Direct] {safeTitle} - S{season:D2} [1080p][WEB-DL][STRM]{langTags}"
            : $"[AnimeKai][StreamHub-Direct] {safeTitle} - S{season:D2}E{episode:D2} [1080p][WEB-DL][STRM]{langTags}";
    }

    internal static async Task<bool> HasVerifiedDubAsync(
        Anime anime,
        int episodeNumber,
        SourceRegistry? animeSources,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (animeSources is null || anime.Id <= 0 || !SourceRegistry.AnyEnabled)
        {
            return false;
        }

        if (DubAvailabilityCache.TryGetValue(anime.Id, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return cached.HasDub;
        }

        var hasDub = false;
        try
        {
            using var dubCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            dubCts.CancelAfter(TimeSpan.FromSeconds(10));
            var matches = await animeSources.SearchAsync(anime, dubCts.Token).ConfigureAwait(false);
            foreach (var match in matches.Where(m => m.Titles.Count > 0))
            {
                var exact = match.Titles.FirstOrDefault(t => SourceRegistry.IsExact(t, anime)) ?? match.Titles[0];
                var sourceKey = SourceRegistry.Key(match.Id, exact.Id);
                var eps = await animeSources.EpisodesAsync(sourceKey, anime, dubCts.Token).ConfigureAwait(false);
                var target = eps.FirstOrDefault(e => e.Number == episodeNumber) ?? eps.FirstOrDefault();
                if (target is null)
                {
                    continue;
                }

                var epKey = SourceRegistry.Key(match.Id, target.Id);
                var dubPlayback = await animeSources.TryResolveDubAsync(anime, target.Number, epKey, dubCts.Token).ConfigureAwait(false);
                if (dubPlayback is { Videos.Count: > 0 })
                {
                    hasDub = true;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "DirectArrHelper dub check skipped for AniList {Id}; defaulting to sub tags.", anime.Id);
            return false;
        }

        DubAvailabilityCache[anime.Id] = (hasDub, DateTime.UtcNow.Add(DubCacheTtl));
        return hasDub;
    }
}
