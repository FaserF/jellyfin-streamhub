using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers;

/// <summary>
/// Provides native Jellyfin Intro/Outro/Recap/Preview media segments and clamped timeline chapters
/// for anime episodes and movies (AnimeKai, local TV/Movies, Emby-bridge .strm) via local NFO markers,
/// AniSkip v2, HiAnime, and Consumet watch metadata (with dub/sub merge and EN-credits outro extension).
/// </summary>
public class AnimeMediaSegmentProvider : IMediaSegmentProvider
{
    private const int MaxMalIdCacheEntries = 512;
    private static readonly TimeSpan MalIdCacheTtl = TimeSpan.FromHours(6);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid SeriesId, int Season), (DateTime ExpiresUtc, int MalId)> MalIdCache = new();

    private static void SetMalIdCache((Guid SeriesId, int Season) key, int malId)
    {
        var now = DateTime.UtcNow;
        MalIdCache[key] = (now.Add(MalIdCacheTtl), malId);
        if (MalIdCache.Count <= MaxMalIdCacheEntries) return;
        foreach (var kv in MalIdCache)
        {
            if (kv.Value.ExpiresUtc <= now) MalIdCache.TryRemove(kv.Key, out _);
        }

        if (MalIdCache.Count > MaxMalIdCacheEntries)
        {
            foreach (var kv in MalIdCache.OrderBy(x => x.Value.ExpiresUtc).Take(MalIdCache.Count - MaxMalIdCacheEntries))
            {
                MalIdCache.TryRemove(kv.Key, out _);
            }
        }
    }
    private static readonly Regex DirectAniListRx = new(@"aniListId=(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CleanTitleNoiseRx = new(@"\s*(?:\(\d{4}\)|\[tvdb(?:id)?-\d+\]|\[tmdb(?:id)?-\d+\]|\[EmbySeries-[^\]]+\])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly AniSkipService _aniSkipService;
    private readonly ILibraryManager _libraryManager;
    private readonly IChapterRepository _chapterRepository;
    private readonly HttpClient _httpClient;
    private readonly ILogger<AnimeMediaSegmentProvider> _logger;
    private readonly AniListCatalog? _aniListCatalog;
    private readonly HiAnimeSource? _hiAnimeSource;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeMediaSegmentProvider"/> class.
    /// </summary>
    public AnimeMediaSegmentProvider(
        AniSkipService aniSkipService,
        ILibraryManager libraryManager,
        IChapterRepository chapterRepository,
        IHttpClientFactory httpClientFactory,
        ILogger<AnimeMediaSegmentProvider> logger,
        AniListCatalog? aniListCatalog = null,
        HiAnimeSource? hiAnimeSource = null)
    {
        _aniSkipService = aniSkipService;
        _libraryManager = libraryManager;
        _chapterRepository = chapterRepository;
        _httpClient = httpClientFactory.CreateClient(nameof(AnimeMediaSegmentProvider));
        _logger = logger;
        _aniListCatalog = aniListCatalog;
        _hiAnimeSource = hiAnimeSource;
    }

    /// <inheritdoc />
    public string Name => "Anime Kai & Fan-Edits (AniSkip & NFO)";

    /// <inheritdoc />
    public ValueTask<bool> Supports(BaseItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Path))
        {
            return ValueTask.FromResult(false);
        }

        if (item is Movie movie)
        {
            return ValueTask.FromResult(IsSupportedMovie(movie));
        }

        if (item is not Episode ep)
        {
            return ValueTask.FromResult(false);
        }

        if (AnimeKaiNfoReader.IsAnimeKaiPath(ep.Path) || HasAnimeProviderId(ep.ProviderIds) || HasAnimeProviderId(ep.Series?.ProviderIds))
        {
            return ValueTask.FromResult(true);
        }

        if (HasAnimeGenre(ep.Series?.Genres))
        {
            return ValueTask.FromResult(true);
        }

        if (!AnimeKaiNfoReader.IsExternalPluginLibraryPath(ep.Path) &&
            ep.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(ep.Path))
        {
            try
            {
                var content = File.ReadAllText(ep.Path);
                if (content.Contains("/StreamHub/DirectStream/anime", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("/AnimeKai/Stream/", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("/AnimeKai/ConsumetHls/", StringComparison.OrdinalIgnoreCase))
                    return ValueTask.FromResult(true);
            }
            catch { /* Ignore unreadable .strm */ }
        }

        return ValueTask.FromResult(false);
    }

    /// <inheritdoc />
    public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(
        MediaSegmentGenerationRequest request,
        CancellationToken cancellationToken)
    {
        var item = _libraryManager.GetItemById(request.ItemId);
        if (item == null || string.IsNullOrWhiteSpace(item.Path))
        {
            return Array.Empty<MediaSegmentDto>();
        }

        var cfg = Plugin.Instance?.Configuration;
        var extendOutro = cfg?.ExtendAnimeOutroToEof ?? true;
        var maxTailSeconds = cfg?.AnimeOutroTailExtensionSeconds ?? 90;
        var writeChapters = cfg?.WriteMediaSegmentChapters ?? true;

        var rawSegments = new List<MediaSegmentDto>();
        long? effectiveDurationTicks = item.RunTimeTicks is > 0 ? item.RunTimeTicks : null;

        // 1. Local .nfo markers (<intro>, <outro>, <recap>, <preview>)
        TryReadNfoSegments(item, rawSegments);

        if (item is Episode episode && episode.IndexNumber is > 0)
        {
            string? strmUrl = null;
            if (episode.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && File.Exists(episode.Path))
            {
                try
                {
                    strmUrl = (await File.ReadAllTextAsync(episode.Path, cancellationToken).ConfigureAwait(false)).Trim();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Could not read .strm file {Path}", episode.Path);
                }
            }

            // 2. If missing Intro/Outro OR missing runtime on .strm, check Consumet watch metadata first when we have a Consumet URL
            //    so durationSeconds is available for AniSkip episodeLength matching and EN-credits extension.
            ConsumetWatchResponse? watch = null;
            var isConsumetStrm = !string.IsNullOrWhiteSpace(strmUrl) &&
                                 (strmUrl.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase) ||
                                  strmUrl.Contains("/AnimeKai/ConsumetHls/", StringComparison.OrdinalIgnoreCase) ||
                                  strmUrl.Contains("/master.m3u8", StringComparison.OrdinalIgnoreCase));
            if (isConsumetStrm && (!HasIntroAndOutro(rawSegments) || effectiveDurationTicks is not > 0))
            {
                try
                {
                    watch = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(
                        _httpClient,
                        strmUrl!,
                        cfg?.ConsumetApiUrl,
                        _logger,
                        cancellationToken,
                        preferredAudio: cfg?.ConsumetPreferredAudio).ConfigureAwait(false);
                    if (effectiveDurationTicks is not > 0 && watch?.DurationSeconds is > 0)
                    {
                        effectiveDurationTicks = TimeSpan.FromSeconds(watch.DurationSeconds.Value).Ticks;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Could not fetch Consumet watch metadata for {Path}", episode.Path);
                }
            }

            // 3. AniSkip v2 + HiAnimeSource whenever Intro or Outro is still missing
            if (!HasIntroAndOutro(rawSegments))
            {
                var resolvedMalId = await ResolveMalIdAsync(episode, strmUrl, cancellationToken).ConfigureAwait(false);
                if (resolvedMalId is > 0)
                {
                    double? epLenSeconds = effectiveDurationTicks is > 0
                        ? TimeSpan.FromTicks(effectiveDurationTicks.Value).TotalSeconds
                        : null;

                    var skipTimes = await _aniSkipService
                        .GetSkipTimesAsync(resolvedMalId.Value, episode.IndexNumber.Value, cancellationToken, epLenSeconds)
                        .ConfigureAwait(false);
                    AddAniSkipSegments(episode.Id, skipTimes, rawSegments);

                    if (_hiAnimeSource != null && !HasIntroAndOutro(rawSegments))
                    {
                        var hiSkip = await _hiAnimeSource
                            .TryGetSkipTimesAsync(resolvedMalId.Value, episode.IndexNumber.Value, cancellationToken)
                            .ConfigureAwait(false);
                        if (hiSkip is { } hs)
                        {
                            AddIfMissing(episode.Id, MediaSegmentType.Intro, hs.IntroStart, hs.IntroEnd, rawSegments);
                            AddIfMissing(episode.Id, MediaSegmentType.Outro, hs.OutroStart, hs.OutroEnd, rawSegments);
                        }
                    }
                }
            }

            // 4. Merge any remaining missing Intro/Outro from Consumet watch metadata
            if (watch != null)
            {
                if (watch.Intro is { } intro && intro.End > intro.Start)
                {
                    AddIfMissing(episode.Id, MediaSegmentType.Intro, intro.Start, intro.End, rawSegments);
                }

                if (watch.Outro is { } outro && outro.End > outro.Start)
                {
                    AddIfMissing(episode.Id, MediaSegmentType.Outro, outro.Start, outro.End, rawSegments);
                }
            }
        }

        var normalized = AnimeSegmentNormalizationHelper.NormalizeSegments(
            item.Id, rawSegments, effectiveDurationTicks, extendOutro, maxTailSeconds,
            cfg?.TreatShortTrailingRegionsAsOutro ?? false, cfg?.ShortTrailingOutroMaxSeconds ?? 5);

        if (normalized.Count > 0 && writeChapters)
        {
            SaveChaptersFromSegments(item, normalized, effectiveDurationTicks);
        }

        return normalized;
    }

    /// <summary>
    /// Ensures timeline chapters are populated (replacing Jellyfin 5-minute dummy chapters while preserving genuine embedded chapters).
    /// Returns true if chapters were written.
    /// </summary>
    internal bool EnsureChaptersForExistingSegments(BaseItem item, IReadOnlyList<MediaSegmentDto> segments, long? effectiveDurationTicks = null)
    {
        if (segments == null || segments.Count == 0)
        {
            return false;
        }

        return SaveChaptersFromSegments(item, segments, effectiveDurationTicks ?? item.RunTimeTicks);
    }

    /// <summary>
    /// Checks whether an item's existing chapters are empty or auto-generated 5-minute dummy chapters.
    /// </summary>
    internal bool HasDummyOrMissingChapters(Guid itemId)
    {
        try
        {
            return AnimeSegmentNormalizationHelper.AreDummyChapters(_chapterRepository.GetChapters(itemId));
        }
        catch
        {
            return false;
        }
    }

    private async Task<int?> ResolveMalIdAsync(Episode episode, string? strmUrl, CancellationToken cancellationToken)
    {
        var seasonNum = episode.ParentIndexNumber ?? 1;
        var cacheKey = (episode.SeriesId, seasonNum);
        if (MalIdCache.TryGetValue(cacheKey, out var cachedMal) && cachedMal.ExpiresUtc > DateTime.UtcNow && cachedMal.MalId > 0)
        {
            return cachedMal.MalId;
        }

        // Direct Series ProviderIds (Season 1 MAL ID or AniList ID for any season)
        var seriesIds = episode.Series?.ProviderIds;
        if (seasonNum == 1 && seriesIds != null &&
            (seriesIds.TryGetValue("Mal", out var malStr) || seriesIds.TryGetValue("MyAnimeList", out malStr)) &&
            int.TryParse(malStr, out var parsedMal) && parsedMal > 0)
        {
            SetMalIdCache(cacheKey, parsedMal);
            return parsedMal;
        }

        if (_aniListCatalog != null)
        {
            int? aniListId = null;
            if (!string.IsNullOrWhiteSpace(strmUrl))
            {
                var m = DirectAniListRx.Match(strmUrl);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var parsedAl) && parsedAl > 0)
                {
                    aniListId = parsedAl;
                }
            }

            if (aniListId is null && seasonNum == 1 && seriesIds != null &&
                seriesIds.TryGetValue("Anilist", out var alStr) && int.TryParse(alStr, out var seriesAl) && seriesAl > 0)
            {
                aniListId = seriesAl;
            }

            if (aniListId is > 0)
            {
                try
                {
                    var anime = await _aniListCatalog.GetAsync(aniListId.Value, cancellationToken).ConfigureAwait(false);
                    if (anime.MalId is > 0)
                    {
                        SetMalIdCache(cacheKey, anime.MalId.Value);
                        return anime.MalId.Value;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Could not resolve MAL ID from AniList ID {AniListId}", aniListId.Value);
                }
            }
        }

        var rawSeriesName = episode.SeriesName;
        var cleanSeriesName = string.IsNullOrWhiteSpace(rawSeriesName)
            ? null
            : CleanTitleNoiseRx.Replace(rawSeriesName, string.Empty).Trim();
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(episode.Series?.Name))
        {
            var c = CleanTitleNoiseRx.Replace(episode.Series.Name, string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(c)) candidates.Add(c);
        }
        if (!string.IsNullOrWhiteSpace(cleanSeriesName) && !candidates.Contains(cleanSeriesName, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(cleanSeriesName);
        }
        if (!string.IsNullOrWhiteSpace(episode.Series?.OriginalTitle) && !candidates.Contains(episode.Series.OriginalTitle.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(episode.Series.OriginalTitle.Trim());
        }

        int? season1MalId = null;
        if (seasonNum > 1 && MalIdCache.TryGetValue((episode.SeriesId, 1), out var s1) && s1.ExpiresUtc > DateTime.UtcNow)
        {
            season1MalId = s1.MalId;
        }

        var allowBaseFallback = seasonNum <= 1 || (episode.IndexNumber is > 24);
        foreach (var cand in candidates)
        {
            var queryTitle = seasonNum > 1 ? $"{cand} Season {seasonNum}" : cand;
            var meta = await ConsumetMetadataEnricher.FetchAsync(_httpClient, queryTitle, _logger, cancellationToken).ConfigureAwait(false);
            if (meta?.MalId is > 0 && (seasonNum <= 1 || meta.MalId != season1MalId))
            {
                SetMalIdCache(cacheKey, meta.MalId.Value);
                return meta.MalId.Value;
            }

            if (seasonNum > 1 && allowBaseFallback)
            {
                meta = await ConsumetMetadataEnricher.FetchAsync(_httpClient, cand, _logger, cancellationToken).ConfigureAwait(false);
                if (meta?.MalId is > 0)
                {
                    SetMalIdCache(cacheKey, meta.MalId.Value);
                    return meta.MalId.Value;
                }
            }
        }

        return null;
    }

    private bool SaveChaptersFromSegments(BaseItem item, IReadOnlyList<MediaSegmentDto> segments, long? effectiveDurationTicks)
    {
        try
        {
            var isStrm = item.Path?.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) == true;
            var existing = _chapterRepository.GetChapters(item.Id);
            if (!isStrm && !AnimeSegmentNormalizationHelper.AreDummyChapters(existing))
            {
                return false;
            }

            var chapters = AnimeSegmentNormalizationHelper.BuildChapters(segments, effectiveDurationTicks);
            if (chapters.Count == 0)
            {
                return false;
            }

            _chapterRepository.SaveChapters(item.Id, chapters);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not save chapters for item {Id}", item.Id);
            return false;
        }
    }

    private static void AddAniSkipSegments(Guid itemId, IReadOnlyList<AniSkipSegment> skipTimes, List<MediaSegmentDto> target)
    {
        foreach (var seg in skipTimes)
        {
            if (seg.EndTime <= seg.StartTime)
            {
                continue;
            }

            var segType = seg.SkipType.ToLowerInvariant() switch
            {
                "op" or "mixed-op" => MediaSegmentType.Intro,
                "ed" or "mixed-ed" or "ending" or "credits" => MediaSegmentType.Outro,
                "recap" => MediaSegmentType.Recap,
                "preview" => MediaSegmentType.Preview,
                _ => MediaSegmentType.Unknown
            };
            if (segType == MediaSegmentType.Unknown)
            {
                continue;
            }

            AddIfMissing(itemId, segType, seg.StartTime, seg.EndTime, target);
        }
    }

    private static void AddIfMissing(Guid itemId, MediaSegmentType type, double startSeconds, double endSeconds, List<MediaSegmentDto> target)
    {
        if (endSeconds <= startSeconds || target.Any(s => s.Type == type)) return;
        target.Add(new MediaSegmentDto { ItemId = itemId, Type = type, StartTicks = TimeSpan.FromSeconds(Math.Max(0, startSeconds)).Ticks, EndTicks = TimeSpan.FromSeconds(endSeconds).Ticks });
    }

    private static bool HasIntroAndOutro(IReadOnlyList<MediaSegmentDto> segments) =>
        segments.Any(s => s.Type == MediaSegmentType.Intro) &&
        segments.Any(s => s.Type == MediaSegmentType.Outro);

    private static bool IsSupportedMovie(Movie movie) =>
        AnimeKaiNfoReader.IsAnimeKaiPath(movie.Path) ||
        HasAnimeProviderId(movie.ProviderIds) ||
        HasAnimeGenre(movie.Genres);

    private static bool HasAnimeProviderId(Dictionary<string, string>? ids) =>
        ids != null && (ids.ContainsKey("Anilist") || ids.ContainsKey("Mal") || ids.ContainsKey("MyAnimeList") || ids.ContainsKey("AniDb") || ids.ContainsKey("Kitsu"));

    private static bool HasAnimeGenre(string[]? genres) =>
        genres?.Any(g => g.Contains("Anime", StringComparison.OrdinalIgnoreCase) || g.Contains("Animation", StringComparison.OrdinalIgnoreCase)) == true;

    private static void TryReadNfoSegments(BaseItem item, List<MediaSegmentDto> segments)
    {
        var nfoPath = Path.ChangeExtension(item.Path, ".nfo");
        if (!File.Exists(nfoPath)) return;
        try
        {
            var root = XDocument.Load(nfoPath).Root;
            if (root == null) return;
            AddNfoElement(root.Element("intro"), MediaSegmentType.Intro, item.Id, segments);
            AddNfoElement(root.Element("outro"), MediaSegmentType.Outro, item.Id, segments);
            AddNfoElement(root.Element("recap"), MediaSegmentType.Recap, item.Id, segments);
            AddNfoElement(root.Element("preview"), MediaSegmentType.Preview, item.Id, segments);
        }
        catch { /* Ignore unreadable NFO */ }
    }

    private static void AddNfoElement(XElement? el, MediaSegmentType type, Guid itemId, List<MediaSegmentDto> segments)
    {
        if (el == null) return;
        if (double.TryParse(el.Element("start")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var start) &&
            double.TryParse(el.Element("end")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var end) &&
            end > start)
        {
            AddIfMissing(itemId, type, start, end, segments);
        }
    }
}
