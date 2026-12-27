using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Result of scanning a Seerr request across all enabled direct StreamHub Film or Anime providers.
/// </summary>
public sealed record SeerrDirectScanResult(
    bool Found,
    string? ProviderId,
    string? ProviderName,
    Uri? StreamUrl,
    int Height,
    bool? H264,
    bool SkippedAsDowngrade,
    string Message);

/// <summary>
/// Scans Seerr movie, TV episode, and anime requests against all providers enabled in
/// <see cref="StreamingConfiguration.SeerrEnabledProviders"/> with unified deduplication and quality comparison.
/// </summary>
public sealed class SeerrDirectScanService(
    FilmSources filmSources,
    SourceRegistry sourceRegistry,
    ILogger<SeerrDirectScanService> logger)
{
    public IReadOnlySet<string> GetEnabledSeerrProviders(PluginConfiguration config, StreamingProviderKind kind)
    {
        StreamingConfigurationMigrator.EnsureMigrated(config.Streaming);
        var byKind = StreamingProviderCatalog.ByKind(kind)
            .Where(d => d.SupportsSeerrScan && config.Streaming.IsSeerrProviderEnabled(d.Id))
            .Select(d => d.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return byKind;
    }

    public async Task<SeerrDirectScanResult> ScanFilmAsync(
        Film film,
        int? season,
        int? episode,
        PluginConfiguration config,
        int existingLocalHeight = 0,
        CancellationToken ct = default)
    {
        var enabled = GetEnabledSeerrProviders(config, StreamingProviderKind.Film);
        if (enabled.Count == 0)
        {
            return new SeerrDirectScanResult(false, null, null, null, 0, null, false, "No Film Seerr scan providers enabled.");
        }

        try
        {
            var versions = await filmSources.ResolveAllAsync(film, season, episode, ct, allowedProviderIds: enabled).ConfigureAwait(false);
            var ranked = UnifiedStreamDeduplicator.DeduplicateAndRank(
                versions,
                config.Streaming.FilmMaxHeight > 0 ? config.Streaming.FilmMaxHeight : null,
                config.Streaming.PreferHighestQualityOnSeerrScan ? false : config.Streaming.FilmPreferH264,
                config.Streaming.DeduplicateStreamsAcrossProviders);

            if (ranked.Count == 0)
            {
                return new SeerrDirectScanResult(false, null, null, null, 0, null, false, "No playable sources found across enabled Seerr providers.");
            }

            var best = ranked[0];
            if (!UnifiedStreamDeduplicator.IsQualityUpgradeOrMatch(best.Height, existingLocalHeight))
            {
                return new SeerrDirectScanResult(
                    false,
                    best.Source.Id,
                    best.Source.Name,
                    best.Videos[0].Url,
                    best.Height,
                    best.H264,
                    true,
                    $"Skipped {best.Source.Name} ({best.Height}p) because local quality is already {existingLocalHeight}p.");
            }

            logger.LogInformation(
                "Seerr direct scan matched {Title} (tmdb={TmdbId}) on {Provider} ({Height}p)",
                film.Title,
                film.Id,
                best.Source.Id,
                best.Height);

            return new SeerrDirectScanResult(
                true,
                best.Source.Id,
                best.Source.Name,
                best.Videos[0].Url,
                best.Height,
                best.H264,
                false,
                $"Matched {best.Label}");
        }
        catch (Exception ex) when (ex is ProviderException && !ct.IsCancellationRequested)
        {
            return new SeerrDirectScanResult(false, null, null, null, 0, null, false, ex.Message);
        }
    }

    public async Task<SeerrDirectScanResult> ScanAnimeAsync(
        Anime anime,
        decimal episodeNumber,
        PluginConfiguration config,
        CancellationToken ct = default)
    {
        var enabled = GetEnabledSeerrProviders(config, StreamingProviderKind.Anime);
        if (enabled.Count == 0)
        {
            return new SeerrDirectScanResult(false, null, null, null, 0, null, false, "No Anime Seerr scan providers enabled.");
        }

        var matches = await sourceRegistry.SearchAsync(anime, ct, allowedProviderIds: enabled).ConfigureAwait(false);
        var normalizedTargets = new[] { anime.Title }
            .Concat(anime.Aliases ?? [])
            .Select(AnimeSourceHelpers.NormalizeTitle)
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        (SeerrDirectScanResult Result, bool HasDub, int WatermarkRank)? best = null;

        foreach (var providerMatch in matches)
        {
            if (providerMatch.Error is not null || providerMatch.Titles.Count == 0)
            {
                continue;
            }

            var bestTitle = providerMatch.Titles.FirstOrDefault(t => normalizedTargets.Contains(AnimeSourceHelpers.NormalizeTitle(t.Title)))
                ?? providerMatch.Titles[0];

            try
            {
                using var providerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                providerCts.CancelAfter(TimeSpan.FromSeconds(10));
                var key = SourceRegistry.Key(providerMatch.Id, bestTitle.Id);
                var episodes = await sourceRegistry.EpisodesAsync(key, anime, providerCts.Token, allowSeerrScan: true).ConfigureAwait(false);
                var ep = episodes.FirstOrDefault(e => e.Number == episodeNumber);
                if (ep is null)
                {
                    continue;
                }

                var epKey = SourceRegistry.Key(providerMatch.Id, ep.Id);
                var dubVideos = AnimeSourceHelpers.FilterAndDeduplicate(
                    await TryResolveSafeAsync(() => sourceRegistry.ResolveDubAsync(epKey, providerCts.Token, allowSeerrScan: true)).ConfigureAwait(false));
                var hasDub = dubVideos.Count > 0;
                var videos = hasDub
                    ? dubVideos
                    : AnimeSourceHelpers.FilterAndDeduplicate(
                        await sourceRegistry.ResolveAsync(epKey, providerCts.Token, allowSeerrScan: true).ConfigureAwait(false));
                if (videos.Count == 0)
                {
                    continue;
                }

                var height = FilmSources.LabelHeight(videos[0].Quality);
                var wmRank = WatermarkPolicyHelper.WatermarkRank(providerMatch.Id, config);
                var candidate = new SeerrDirectScanResult(
                    true,
                    providerMatch.Id,
                    providerMatch.Name,
                    videos[0].Url,
                    height,
                    null,
                    false,
                    $"Matched anime {anime.Title} Ep {episodeNumber} on {providerMatch.Name} ({(hasDub ? "dub" : "sub")}, {height}p)");

                if (best is null ||
                    (hasDub && !best.Value.HasDub) ||
                    (hasDub == best.Value.HasDub && height > best.Value.Result.Height) ||
                    (hasDub == best.Value.HasDub && height == best.Value.Result.Height && wmRank < best.Value.WatermarkRank))
                {
                    best = (candidate, hasDub, wmRank);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Seerr anime scan failed on {Provider} for {Title}", providerMatch.Id, anime.Title);
            }
        }

        if (best is not null)
        {
            return best.Value.Result;
        }

        return new SeerrDirectScanResult(false, null, null, null, 0, null, false, "No anime episode match across enabled Seerr providers.");
    }

    private static async Task<IReadOnlyList<ResolvedVideo>> TryResolveSafeAsync(Func<Task<IReadOnlyList<ResolvedVideo>>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception)
        {
            return [];
        }
    }
}
