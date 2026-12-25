using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Api;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Rezero;

/// <summary>
/// Provider implementation for Re:Zero - The Perfect Run fan re-cut.
/// Supports both fast adaptive HLS master streaming and direct HTTPS MP4 downloads.
/// </summary>
public partial class RezeroStreamProvider : IAnimeStreamProvider
{
    private static readonly Regex DirectMp4UrlRegex = new(@"/downloads/([^/]+)/([^/]+)/([^/?#]+)\.mp4", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex HlsUrlRegex = new(@"/HLS/([^/]+)/([^/]+)/[^/]+/([^/]+)/index\.m3u8", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ArcFileRegex = new(@"\[Arc\s*0?(\d+)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EpFileRegex = new(@"Episode\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SeasonEpFileRegex = new(@"S\d+E(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly IRezeroApiClient _apiClient;
    private readonly IRezeroDownloadService _downloadService;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<RezeroStreamProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RezeroStreamProvider"/> class.
    /// </summary>
    public RezeroStreamProvider(
        IRezeroApiClient apiClient,
        IRezeroDownloadService downloadService,
        ILibraryManager libraryManager,
        ILogger<RezeroStreamProvider> logger)
    {
        _apiClient = apiClient;
        _downloadService = downloadService;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public string ProviderId => "rezero";

    /// <inheritdoc />
    public string DisplayName => "Re:Zero - The Perfect Run";

    /// <inheritdoc />
    public bool IsEnabled(PluginConfiguration config) => config.EnableRezero;

    /// <inheritdoc />
    public async Task<ProviderSyncResult> SyncEpisodesAsync(SyncContext context, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var config = context.Configuration;
        _logger.LogInformation("Starting Re:Zero sync (Mode: {Mode}, Format: {Format})...", config.SyncMode, config.StreamFormat);

        var videosResponse = await _apiClient.GetArcsAsync(cancellationToken).ConfigureAwait(false);
        if (videosResponse?.Arcs == null || videosResponse.Arcs.Count == 0)
        {
            return new ProviderSyncResult(ProviderId, DisplayName, false, 0, "No Re:Zero arcs retrieved from upstream API.");
        }

        var showDir = ResolveShowDirectory(config, context.StorageRoot);
        var seasonDir = Path.Combine(showDir, config.SeasonFolder);
        Directory.CreateDirectory(seasonDir);
        var writeDir = seasonDir;

        var isStandalone = string.Equals(config.IntegrationMode, "StandaloneSeries", StringComparison.OrdinalIgnoreCase);
        // Keep Season 00 unlocked when sharing with official specials (<100); each Perfect Run .nfo locks itself.
        var seasonPlot = "Chronological narrative fan re-cut of Re:Zero - Starting Life in Another World (Arcs 1-6).";
        var seasonTitle = isStandalone ? "Re:Zero - The Perfect Run" : "Specials";
        var seasonNfo = Path.Combine(writeDir, "season.nfo");
        var seasonNfoContent = AnimeStorageLinker.BuildSeasonNfo(
            seasonTitle,
            config.SeasonNumber,
            seasonPlot,
            lockData: LockPolicyHelper.ShouldLockItem(
                isFanEdit: isStandalone,
                hasValidTitle: !string.IsNullOrWhiteSpace(seasonTitle),
                hasValidPlot: AnimeNfoBuilder.IsValidPlot(seasonPlot),
                isEpisode: false));
        await AnimeStorageLinker.WriteIfChangedAsync(seasonNfo, seasonNfoContent, cancellationToken).ConfigureAwait(false);

        // tvshow.nfo
        var tvshowNfo = Path.Combine(showDir, "tvshow.nfo");
        if (!File.Exists(tvshowNfo))
        {
            var title = isStandalone ? config.StandaloneSeriesTitle : "Re:Zero - Starting Life in Another World";
            var desc = isStandalone
                ? "A seamless chronological recut of Re:Zero - Starting Life in Another World without commercial breaks, duplicate scenes, or pacing bloat."
                : "Shortly after being summoned to a new world, Subaru Natsuki and his new female companion are brutally murdered. But then he awakes to find himself in the same alley, with the same thugs, the same girl, and the day begins to repeat.";
            var content = AnimeStorageLinker.BuildTvShowNfo(
                title,
                desc,
                isStandalone ? "Re:Zero - The Perfect Run" : "Re：ゼロから始める異世界生活",
                new[] { "Animation", "Anime", "Fantasy", "Drama", "Psychological", "Thriller" },
                "White Fox",
                isStandalone ? "https://rezeroperfect.run/juicy_prototype/images/arc1.jpg" : null,
                "305089",
                imdbId: "tt5607616",
                imdbRating: 8.1,
                tmdbId: "65942");
            await AnimeStorageLinker.WriteIfChangedAsync(tvshowNfo, content, cancellationToken).ConfigureAwait(false);
        }

        var syncedBaseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        var globalIndex = !isStandalone && config.SeasonNumber == 0 ? 101 : 1;
        var isDownload = string.Equals(config.SyncMode, "Download", StringComparison.OrdinalIgnoreCase);

        using var arcGate = new SemaphoreSlim(2, 2);
        var prefetchedArcs = await Task.WhenAll(
            videosResponse.Arcs.Select(async a =>
            {
                await arcGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    return await _apiClient.GetArcEpisodesAsync(a.Id, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    arcGate.Release();
                }
            })).ConfigureAwait(false);

        for (var i = 0; i < videosResponse.Arcs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var arc = videosResponse.Arcs[i];
            var arcEps = prefetchedArcs[i];
            if (arcEps?.Episodes == null || arcEps.Episodes.Count == 0) continue;

            foreach (var ep in arcEps.Episodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var epTitle = string.IsNullOrWhiteSpace(ep.Title) ? $"Episode {ep.Number}" : ep.Title;
                var fileNameBase = $"Re ZERO Starting Life in Another World - S{config.SeasonNumber:D2}E{globalIndex:D2} - [Arc {arc.Number:D2}] {Sanitize(epTitle)}";
                syncedBaseNames.Add(fileNameBase);

                var nfoFile = Path.Combine(writeDir, $"{fileNameBase}.nfo");
                var displayTitle = epTitle.StartsWith("Episode ", StringComparison.OrdinalIgnoreCase)
                    ? $"{arc.Title} - Part {ep.Number} (Arc {arc.Number:D2})"
                    : $"{epTitle} (Arc {arc.Number:D2})";
                var animeEpsInfo = string.IsNullOrWhiteSpace(arc.AnimeEpisodes) ? string.Empty : $" | {arc.AnimeEpisodes}";
                var epPlot = $"Arc {arc.Number:D2}: {arc.Title} — Part {ep.Number}/{arcEps.Episodes.Count}{animeEpsInfo}\n\n{arc.Description}".Trim();

                var epNfo = AnimeStorageLinker.BuildEpisodeNfo(
                    displayTitle,
                    isStandalone ? config.StandaloneSeriesTitle : "Re:Zero - Starting Life in Another World",
                    config.SeasonNumber,
                    globalIndex,
                    epPlot,
                    !string.IsNullOrWhiteSpace(arc.WatchArtwork) ? arc.WatchArtwork : arc.Artwork,
                    config.PreferredLanguage.Contains("en") ? "eng" : "jpn",
                    !config.PreferredCaptions.Equals("clean", StringComparison.OrdinalIgnoreCase),
                    ep.Segments?.Intro?.Start,
                    ep.Segments?.Intro?.End,
                    ep.Segments?.Outro?.Start,
                    ep.Segments?.Outro?.End,
                    rating: 8.1,
                    aired: ResolveArcAirDate(arc.Number, ep.Number));

                await AnimeStorageLinker.WriteIfChangedAsync(nfoFile, epNfo, cancellationToken).ConfigureAwait(false);

                if (isDownload)
                {
                    var dlUrl = _apiClient.ResolveDownloadUrl(ep, arc, "jp", "cc");
                    if (string.IsNullOrWhiteSpace(dlUrl))
                    {
                        continue;
                    }

                    var destMp4 = Path.Combine(writeDir, $"{fileNameBase}.mp4");
                    var dlResult = await _downloadService.DownloadEpisodeAsync(dlUrl, destMp4, config.SkipExistingDownloads, cancellationToken).ConfigureAwait(false);
                    if (dlResult.Succeeded && config.CleanOppositeModeFiles)
                    {
                        AnimeStorageLinker.TryDeleteOppositeStrm(writeDir, null, fileNameBase);
                    }
                }
                else
                {
                    var streamUrl = _apiClient.ResolveStreamUrl(ep, arc, config.PreferredLanguage, config.PreferredCaptions, config.PreferredQuality, config.StreamFormat);
                    if (string.IsNullOrWhiteSpace(streamUrl))
                    {
                        continue;
                    }

                    streamUrl = RewriteToSeekableMkvUrl(streamUrl, config.PublicServerUrl);
                    var strmFile = Path.Combine(writeDir, $"{fileNameBase}.strm");
                    await AnimeStorageLinker.WriteIfChangedAsync(strmFile, streamUrl, cancellationToken).ConfigureAwait(false);
                }

                total++;
                globalIndex++;
            }

            progress?.Report((double)(i + 1) / videosResponse.Arcs.Count * 100.0);
        }

        // Only prune stale Perfect Run ([Arc ...]) files so official Re:Zero specials (S00E01-E99) are preserved
        if (Directory.Exists(writeDir))
        {
            foreach (var file in Directory.EnumerateFiles(writeDir))
            {
                var baseName = Path.GetFileNameWithoutExtension(file);
                if (baseName.Contains("[Arc ", StringComparison.OrdinalIgnoreCase) && !syncedBaseNames.Contains(baseName))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (IOException)
                    {
                        // ignore transient lock
                    }
                }
            }
        }

        await AnimeStorageLinker.SanitizeSpecialsPlacementAsync(_libraryManager, seasonDir, seasonDir, _logger, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Re:Zero sync completed: {Count} episodes.", total);
        return new ProviderSyncResult(ProviderId, DisplayName, true, total, $"Synchronized {total} Re:Zero episodes.");
    }

}
