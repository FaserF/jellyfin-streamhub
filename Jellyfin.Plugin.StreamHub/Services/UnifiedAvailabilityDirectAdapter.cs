using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Features.Streaming.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Direct StreamHub provider adapters (Dexter/FilmSources, SourceRegistry anime sites, and real Jellyfin MediaStreams)
/// used by <see cref="UnifiedAvailabilityService"/> with timeouts and negative caching to avoid upstream spam.
/// </summary>
internal static class UnifiedAvailabilityDirectAdapter
{
    private static readonly ConcurrentDictionary<string, DateTime> DirectNegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(15);

    internal static HashSet<string> GetEnabledDirectIds(PluginConfiguration config, StreamingProviderKind kind)
    {
        StreamingConfigurationMigrator.EnsureMigrated(config.Streaming);
        return StreamingProviderCatalog.ByKind(kind)
            .Where(d => config.Streaming.IsProviderEnabled(d.Id) || config.Streaming.IsSeerrProviderEnabled(d.Id))
            .Select(d => d.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static (IReadOnlyList<string> Qualities, IReadOnlyList<string> Audio, IReadOnlyList<string> Subs, bool HasDub, bool HasSub)
        ExtractJellyfinLibraryStreams(BaseItem item)
    {
        var streams = item.GetMediaStreams() ?? [];
        if (streams.Count == 0 && item is Series series)
        {
            streams = series.GetRecursiveChildren()
                .OfType<Episode>()
                .Take(3)
                .SelectMany(ep => ep.GetMediaStreams() ?? [])
                .ToList();
        }

        if (streams.Count == 0)
        {
            return ([], [], [], false, true);
        }

        var qualities = streams
            .Where(s => s.Type == MediaStreamType.Video && s.Height is > 0)
            .Select(s => $"{s.Height}p")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(q => int.TryParse(q.TrimEnd('p'), out var h) ? h : 0)
            .ToList();

        var audio = streams
            .Where(s => s.Type == MediaStreamType.Audio && !string.IsNullOrWhiteSpace(s.Language))
            .Select(s => s.Language!.Trim().ToLowerInvariant())
            .Where(l => l != "und")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var subs = streams
            .Where(s => s.Type == MediaStreamType.Subtitle && !string.IsNullOrWhiteSpace(s.Language))
            .Select(s => s.Language!.Trim().ToLowerInvariant())
            .Where(l => l != "und")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var hasDub = audio.Any(l => l is "eng" or "en" or "deu" or "ger" or "de");
        var hasSub = subs.Count > 0 || audio.Count == 0;
        return (qualities, audio, subs, hasDub, hasSub);
    }

    internal static async Task CheckFilmSourcesAsync(
        FilmSources filmSources,
        string query,
        string mediaType,
        string? tmdbId,
        int? season,
        PluginConfiguration config,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings,
        CancellationToken ct)
    {
        if (!int.TryParse(tmdbId, out var parsedTmdb) || parsedTmdb <= 0)
        {
            return;
        }

        var enabledIds = GetEnabledDirectIds(config, StreamingProviderKind.Film);
        if (enabledIds.Count == 0)
        {
            return;
        }

        var targetSeason = season is > 0 ? season : 1;
        var negKey = $"film|{mediaType}|{parsedTmdb}|{targetSeason}|{string.Join(',', enabledIds.Order())}";
        if (IsNegativelyCached(negKey))
        {
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var kind = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? FilmKind.Movie : FilmKind.Tv;
            var film = new Film(parsedTmdb, kind, query, null, string.Empty, null, null, false);
            var versions = await filmSources.ResolveAllAsync(
                film,
                kind == FilmKind.Tv ? targetSeason : null,
                kind == FilmKind.Tv ? 1 : null,
                cts.Token,
                grace: TimeSpan.FromSeconds(2),
                allowedProviderIds: enabledIds).ConfigureAwait(false);

            if (versions.Count == 0)
            {
                MarkNegative(negKey);
                return;
            }

            foreach (var v in versions)
            {
                var qSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var aSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var hasDub = false;
                var hasSub = v.Videos.Any(vid => vid.HardcodedEnglishSubtitles || vid.Subtitles is { Count: > 0 });
                foreach (var vid in v.Videos)
                {
                    if (v.Height > 0)
                    {
                        qSet.Add($"{v.Height}p");
                    }

                    var hint = $"{vid.Quality} {Path.GetFileName(vid.Url.AbsolutePath)}";
                    var (qs, aus, dub, sub) = UnifiedAvailabilityService.ParseReleaseSignals(hint);
                    foreach (var q in qs) qSet.Add(q);
                    foreach (var a in aus) aSet.Add(a);
                    hasDub |= dub;
                    hasSub |= sub;
                }

                if (qSet.Count == 0 && v.Height > 0)
                {
                    qSet.Add($"{v.Height}p");
                }

                matches.Add(new SourceAvailabilityMatch(
                    Source: $"direct:{v.Source.Id}",
                    Kind: "streaming",
                    Title: query,
                    MatchedId: $"{parsedTmdb}",
                    MediaType: mediaType,
                    Available: v.Videos.Count > 0,
                    Qualities: qSet.ToList(),
                    AudioLanguages: aSet.Count > 0 ? aSet.ToList() : ["jpn"],
                    SubtitleLanguages: hasSub ? ["eng"] : [],
                    HasDub: hasDub,
                    HasSub: hasSub || !hasDub,
                    EpisodeCount: null,
                    Score: hasDub ? 86 : 80,
                    Notes: $"Direct {v.Source.Name} ({v.Videos.Count} video(s))"));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            MarkNegative(negKey);
            warnings.Add($"direct-film: {ex.Message}");
        }
    }

    internal static async Task CheckDirectAnimeSourcesAsync(
        SourceRegistry sourceRegistry,
        string query,
        string? altTitle,
        string mediaType,
        PluginConfiguration config,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings,
        CancellationToken ct)
    {
        if (string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var enabledIds = GetEnabledDirectIds(config, StreamingProviderKind.Anime);
        if (enabledIds.Count == 0)
        {
            return;
        }

        var negKey = $"anime|{ConsumetTitleResolver.NormalizeComparisonKey(query)}|{string.Join(',', enabledIds.Order())}";
        if (IsNegativelyCached(negKey))
        {
            return;
        }

        var aliases = string.IsNullOrWhiteSpace(altTitle) ? Array.Empty<string>() : new[] { altTitle.Trim() };
        var probeAnime = new Anime(0, query, aliases, null, string.Empty, null, null, false, []);
        var normTargets = new[] { query, altTitle }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => ConsumetTitleResolver.NormalizeComparisonKey(t!))
            .Where(k => !string.IsNullOrEmpty(k))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var searchResults = await sourceRegistry.SearchAsync(probeAnime, cts.Token, allowedProviderIds: enabledIds).ConfigureAwait(false);
            var added = 0;

            foreach (var providerResult in searchResults)
            {
                if (providerResult.Error is not null || providerResult.Titles.Count == 0)
                {
                    continue;
                }

                var matchedTitle = providerResult.Titles.FirstOrDefault(t =>
                    normTargets.Any(nt => ConsumetTitleResolver.NormalizeComparisonKey(t.Title).Contains(nt, StringComparison.Ordinal)));
                if (matchedTitle is null)
                {
                    continue;
                }

                var epCount = 0;
                var hasDub = false;
                var qualities = new List<string>();
                try
                {
                    using var epCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    epCts.CancelAfter(TimeSpan.FromSeconds(6));
                    var seriesKey = SourceRegistry.Key(providerResult.Id, matchedTitle.Id);
                    var eps = await sourceRegistry.EpisodesAsync(seriesKey, probeAnime, epCts.Token, allowSeerrScan: true).ConfigureAwait(false);
                    epCount = eps.Count;
                    if (epCount > 0)
                    {
                        var firstEpKey = SourceRegistry.Key(providerResult.Id, eps[0].Id);
                        var subTask = SafeResolveAsync(() => sourceRegistry.ResolveAsync(firstEpKey, epCts.Token, allowSeerrScan: true));
                        var dubTask = SafeResolveAsync(() => sourceRegistry.ResolveDubAsync(firstEpKey, epCts.Token, allowSeerrScan: true));
                        await Task.WhenAll(subTask, dubTask).ConfigureAwait(false);
                        var subVideos = await subTask.ConfigureAwait(false);
                        var dubVideos = await dubTask.ConfigureAwait(false);
                        hasDub = dubVideos.Count > 0;
                        qualities = subVideos.Concat(dubVideos)
                            .Select(v => FilmSources.LabelHeight(v.Quality))
                            .Where(h => h > 0)
                            .Distinct()
                            .OrderByDescending(h => h)
                            .Select(h => $"{h}p")
                            .ToList();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    warnings.Add($"direct:{providerResult.Id}: {ex.Message}");
                }

                matches.Add(new SourceAvailabilityMatch(
                    Source: $"direct:{providerResult.Id}",
                    Kind: "streaming",
                    Title: matchedTitle.Title,
                    MatchedId: matchedTitle.Id,
                    MediaType: mediaType,
                    Available: epCount > 0,
                    Qualities: qualities,
                    AudioLanguages: hasDub ? ["jpn", "eng"] : ["jpn"],
                    SubtitleLanguages: ["eng"],
                    HasDub: hasDub,
                    HasSub: true,
                    EpisodeCount: epCount > 0 ? epCount : null,
                    Score: hasDub ? 85 : 79,
                    Notes: hasDub ? $"Direct {providerResult.Name} (dub verified)" : $"Direct {providerResult.Name} (sub/JP)"));
                added++;
            }

            if (added == 0)
            {
                MarkNegative(negKey);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            MarkNegative(negKey);
            warnings.Add($"direct-anime: {ex.Message}");
        }
    }

    private static async Task<IReadOnlyList<ResolvedVideo>> SafeResolveAsync(Func<Task<IReadOnlyList<ResolvedVideo>>> call)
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

    private static bool IsNegativelyCached(string key) =>
        DirectNegativeCache.TryGetValue(key, out var at) && (DateTime.UtcNow - at) < NegativeCacheTtl;

    private static void MarkNegative(string key)
    {
        if (DirectNegativeCache.Count > 512)
        {
            DirectNegativeCache.Clear();
        }

        DirectNegativeCache[key] = DateTime.UtcNow;
    }
}
