using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Providers;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Backfills missing/incomplete Intro, Outro (incl. EN credits EOF extension), Recap, Preview segments
/// and replaces Jellyfin 5-minute dummy chapters across all anime episodes (AnimeKai, local TV, Emby-bridge).
/// </summary>
public sealed class AnimeMediaSegmentBackfillTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSegmentManager _mediaSegmentManager;
    private readonly IEnumerable<IMediaSegmentProvider> _segmentProviders;
    private readonly ILogger<AnimeMediaSegmentBackfillTask> _logger;

    public AnimeMediaSegmentBackfillTask(
        ILibraryManager libraryManager,
        IMediaSegmentManager mediaSegmentManager,
        IEnumerable<IMediaSegmentProvider> segmentProviders,
        ILogger<AnimeMediaSegmentBackfillTask> logger)
    {
        _libraryManager = libraryManager;
        _mediaSegmentManager = mediaSegmentManager;
        _segmentProviders = segmentProviders;
        _logger = logger;
    }

    public string Name => "Backfill Anime Media Segments & Chapters";
    public string Key => "StreamHubAnimeSegmentBackfill";
    public string Description => "Fills missing Intro/Outro segments (including EN credits EOF extension) and replaces dummy 5-minute chapters for all supported anime episodes.";
    public string Category => "StreamHub";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(3.5).Ticks
        }
    };

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var animeSegProvider = _segmentProviders.OfType<AnimeMediaSegmentProvider>().FirstOrDefault();
        if (animeSegProvider == null)
        {
            _logger.LogWarning("AnimeMediaSegmentProvider is not registered; aborting backfill.");
            progress.Report(100);
            return;
        }

        var cfg = Plugin.Instance?.Configuration;
        var extendOutro = cfg?.ExtendAnimeOutroToEof ?? true;
        var maxTailSeconds = cfg?.AnimeOutroTailExtensionSeconds ?? 90;
        var treatShortTrailing = cfg?.TreatShortTrailingRegionsAsOutro ?? false;
        var shortTrailingMaxSeconds = cfg?.ShortTrailingOutroMaxSeconds ?? 5;
        var writeChapters = cfg?.WriteMediaSegmentChapters ?? true;

        // Prefetch all Series once in bounded pages to avoid 40k+ N+1 Postgres queries and 6-LEFT-JOIN spills.
        var seriesById = LibraryQueryHelper.GetItemsPaged(
            _libraryManager,
            new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                IsVirtualItem = false
            }).OfType<Series>().ToDictionary(s => s.Id);

        var allEpisodes = LibraryQueryHelper.GetItemsPaged(
            _libraryManager,
            new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                IsVirtualItem = false
            }).OfType<Episode>().ToList();

        var candidates = new List<Episode>();
        foreach (var ep in allEpisodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(ep.Path))
            {
                continue;
            }

            if (AnimeKaiNfoReader.IsAnimeKaiPath(ep.Path) || HasAnimeProviderId(ep.ProviderIds))
            {
                candidates.Add(ep);
                continue;
            }

            if (ep.SeriesId != Guid.Empty && seriesById.TryGetValue(ep.SeriesId, out var series))
            {
                if (HasAnimeProviderId(series.ProviderIds) || HasAnimeGenre(series.Genres))
                {
                    candidates.Add(ep);
                    continue;
                }
            }
        }

        // Prioritize /data/animekai/ episodes first so user-facing StreamHub anime are updated immediately.
        candidates = candidates
            .OrderByDescending(e => AnimeKaiNfoReader.IsAnimeKaiPath(e.Path))
            .ThenBy(e => e.SeriesName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.ParentIndexNumber ?? 0)
            .ThenBy(e => e.IndexNumber ?? 0)
            .ToList();

        _logger.LogInformation("Anime segment backfill starting: {Count} supported episodes (of {Total} total).", candidates.Count, allEpisodes.Count);

        var updated = 0;
        var chaptersFixed = 0;
        var skipped = 0;
        var processed = 0;
        using var gate = new SemaphoreSlim(4, 4);

        var tasks = candidates.Select(async ep =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var libOpts = _libraryManager.GetLibraryOptions(ep);
                var existing = (await _mediaSegmentManager.GetSegmentsAsync(ep, null, libOpts, false).ConfigureAwait(false)).ToList();
                var needsSegs = AnimeSegmentNormalizationHelper.NeedsRefresh(existing, ep.RunTimeTicks, extendOutro, maxTailSeconds, treatShortTrailing, shortTrailingMaxSeconds);
                var needsChapters = writeChapters && animeSegProvider.HasDummyOrMissingChapters(ep.Id);

                if (!needsSegs)
                {
                    if (needsChapters && existing.Count > 0 && animeSegProvider.EnsureChaptersForExistingSegments(ep, existing))
                    {
                        Interlocked.Increment(ref chaptersFixed);
                    }
                    else
                    {
                        Interlocked.Increment(ref skipped);
                    }

                    return;
                }

                var fresh = await animeSegProvider.GetMediaSegments(
                    new MediaSegmentGenerationRequest
                    {
                        ItemId = ep.Id,
                        ExistingSegments = Array.Empty<MediaSegmentDto>()
                    },
                    cancellationToken).ConfigureAwait(false);

                if (fresh.Count == 0)
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }

                var providerId = ResolveProviderId(_mediaSegmentManager, ep, animeSegProvider.Name);
                if (!string.IsNullOrWhiteSpace(providerId))
                {
                    await _mediaSegmentManager.DeleteSegmentsAsync(ep.Id, cancellationToken).ConfigureAwait(false);
                    foreach (var seg in fresh)
                    {
                        if (seg.Id == Guid.Empty)
                        {
                            seg.Id = Guid.NewGuid();
                        }

                        await _mediaSegmentManager.CreateSegmentAsync(seg, providerId).ConfigureAwait(false);
                    }

                    Interlocked.Increment(ref updated);
                }
                else
                {
                    Interlocked.Increment(ref skipped);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Anime segment backfill failed for {Series} S{S}E{E}", ep.SeriesName, ep.ParentIndexNumber, ep.IndexNumber);
                Interlocked.Increment(ref skipped);
            }
            finally
            {
                var done = Interlocked.Increment(ref processed);
                if (candidates.Count > 0)
                {
                    progress.Report(Math.Min(100.0, done * 100.0 / candidates.Count));
                }

                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        progress.Report(100);
        _logger.LogInformation(
            "Anime segment backfill complete: scanned={Scanned}, updated={Updated}, chaptersFixed={ChaptersFixed}, skipped={Skipped}.",
            candidates.Count, updated, chaptersFixed, skipped);
    }

    private static bool HasAnimeProviderId(Dictionary<string, string>? ids) =>
        ids != null && (ids.ContainsKey("Anilist") || ids.ContainsKey("Mal") || ids.ContainsKey("MyAnimeList") || ids.ContainsKey("AniDb") || ids.ContainsKey("Kitsu"));

    private static bool HasAnimeGenre(string[]? genres) =>
        genres?.Any(g => g.Contains("Anime", StringComparison.OrdinalIgnoreCase) || g.Contains("Animation", StringComparison.OrdinalIgnoreCase)) == true;

    internal static string? ResolveProviderId(IMediaSegmentManager manager, BaseItem item, string providerName)
    {
        var supported = manager.GetSupportedProviders(item).ToList();
        var match = supported.FirstOrDefault(p => string.Equals(p.Item1, providerName, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(match.Item2))
        {
            return match.Item2;
        }

        return supported.FirstOrDefault(p => string.Equals(p.Item2, providerName, StringComparison.OrdinalIgnoreCase)).Item1;
    }
}
