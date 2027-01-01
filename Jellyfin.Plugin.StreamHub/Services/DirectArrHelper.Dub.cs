using System.Collections.Concurrent;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class DirectArrHelper
{
    private static readonly ConcurrentDictionary<int, (bool HasDub, DateTime ExpiresUtc)> DubAvailabilityCache = new();
    private static readonly TimeSpan DubCacheTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan DubFailureCacheTtl = TimeSpan.FromMinutes(10);

    internal static void CacheDubFailure(int animeId)
    {
        if (animeId > 0)
        {
            DubAvailabilityCache[animeId] = (false, DateTime.UtcNow.Add(DubFailureCacheTtl));
        }
    }

    internal static string BuildDirectAnimeReleaseTitle(string title, int season, int episode, bool hasDub, bool isPack = false)
    {
        var safeTitle = StripSeasonSuffix(SanitizeTitle(title));
        if (string.IsNullOrWhiteSpace(safeTitle))
        {
            safeTitle = SanitizeTitle(title);
        }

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
            dubCts.CancelAfter(TimeSpan.FromSeconds(5));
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
            CacheDubFailure(anime.Id);
            logger.LogDebug(ex, "DirectArrHelper dub check skipped for AniList {Id}; defaulting to sub tags for {TtlMinutes}m.", anime.Id, (int)DubFailureCacheTtl.TotalMinutes);
            return false;
        }

        DubAvailabilityCache[anime.Id] = (hasDub, DateTime.UtcNow.Add(DubCacheTtl));
        return hasDub;
    }

    internal static bool IsDirectAnimeMovie(Anime anime, string? mediaType = null) =>
        string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase)
        || string.Equals(anime.Format, "MOVIE", StringComparison.OrdinalIgnoreCase);

    private static async Task<(string TargetDir, int EpisodesWritten)> WriteDirectAnimeMovieAsync(
        Anime anime,
        string title,
        string storageRoot,
        Configuration.PluginConfiguration config,
        string? tmdbId,
        CancellationToken cancellationToken)
    {
        var folderName = SanitizePath(anime.Year.HasValue ? $"{title} ({anime.Year.Value})" : title);
        var moviesRoot = AnimeStorageLinker.ResolveMoviesStorageRoot(storageRoot);
        var movieDir = Path.Combine(moviesRoot, folderName);
        Directory.CreateDirectory(movieDir);

        var nfoPath = Path.Combine(movieDir, "movie.nfo");
        if (!File.Exists(nfoPath))
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>");
            sb.AppendLine("<movie>");
            sb.AppendLine($"  <title>{System.Security.SecurityElement.Escape(title)}</title>");
            if (anime.Year.HasValue)
            {
                sb.AppendLine($"  <year>{anime.Year.Value}</year>");
            }

            sb.AppendLine($"  <anilistid>{anime.Id}</anilistid>");
            if (!string.IsNullOrWhiteSpace(tmdbId))
            {
                sb.AppendLine($"  <tmdbid>{System.Security.SecurityElement.Escape(tmdbId.Trim())}</tmdbid>");
            }

            sb.AppendLine("</movie>");
            await File.WriteAllTextAsync(nfoPath, sb.ToString(), cancellationToken).ConfigureAwait(false);
        }

        var strmPath = Path.Combine(movieDir, $"{folderName}.strm");
        var streamUrl = BuildSignedDirectAnimeUrl(config, anime.Id, 1);
        await File.WriteAllTextAsync(strmPath, streamUrl, cancellationToken).ConfigureAwait(false);
        return (movieDir, 1);
    }

    internal static async Task<(int EpisodesWritten, int SeasonsSynced)> FulfillDirectAnimeFranchiseAsync(
        int primaryAniListId,
        string title,
        string storageRoot,
        AniListCatalog aniList,
        SourceRegistry sourceRegistry,
        Configuration.PluginConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken,
        string? tmdbId = null,
        string? mediaType = null)
    {
        var seasonsToFulfill = new List<(int Season, int AniListId)> { (1, primaryAniListId) };
        if (!string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var aniPage = await aniList.BrowseAsync("search", 1, cancellationToken, title).ConfigureAwait(false);
                var primary = aniPage.Items.FirstOrDefault(a => a.Id == primaryAniListId);
                if (primary is null || !IsDirectAnimeMovie(primary, mediaType))
                {
                    var discovered = DiscoverFranchiseSeasons(aniPage.Items, title, primary);
                    if (discovered.Count > 0)
                    {
                        seasonsToFulfill = discovered.Select(d => (d.Season, d.Item.Id)).ToList();
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Franchise season discovery skipped for {Title}; fulfilling season 1.", LogSanitizer.Sanitize(title));
            }
        }

        var epsTotal = 0;
        var seasonsSynced = 0;
        foreach (var (sNum, aniId) in seasonsToFulfill)
        {
            var (_, epsWritten) = await FulfillDirectAnimeAsync(
                aniId, title, sNum, null, storageRoot, aniList, sourceRegistry, config, logger, cancellationToken, tmdbId, null, mediaType).ConfigureAwait(false);
            if (epsWritten > 0)
            {
                epsTotal += epsWritten;
                seasonsSynced++;
            }
        }

        return (epsTotal, seasonsSynced);
    }
}
