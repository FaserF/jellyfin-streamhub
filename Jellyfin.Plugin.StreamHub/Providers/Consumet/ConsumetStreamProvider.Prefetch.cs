using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

public partial class ConsumetStreamProvider
{
    internal static string RewriteToSeekableMkvUrl(string streamUrl, string? publicServerUrl)
    {
        var effectivePublic = !string.IsNullOrWhiteSpace(publicServerUrl)
            ? publicServerUrl
            : ResolveFallbackPublicServerUrl();
        if (string.IsNullOrWhiteSpace(effectivePublic) || string.IsNullOrWhiteSpace(streamUrl)) return streamUrl;
        var match = System.Text.RegularExpressions.Regex.Match(streamUrl, @"^https?://[^/]+/anime/([^/]+)/stream/([^/]+)/master\.m3u8", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? $"{effectivePublic.Trim().TrimEnd('/')}/AnimeKai/Stream/consumet/{match.Groups[1].Value}/{match.Groups[2].Value}.mkv" : streamUrl;
    }

    private static string? ResolveFallbackPublicServerUrl()
    {
        var cfg = Plugin.Instance?.Configuration;
        if (!string.IsNullOrWhiteSpace(cfg?.PublicServerUrl)) return cfg.PublicServerUrl;
        if (!string.IsNullOrWhiteSpace(cfg?.NewsletterJellyfinUrl)) return cfg.NewsletterJellyfinUrl;
        var envUrl = Environment.GetEnvironmentVariable("JELLYFIN_PublishedServerUrl");
        return string.IsNullOrWhiteSpace(envUrl) ? null : envUrl.Trim();
    }

    private string ResolveTargetDirectory(PluginConfiguration config, string storageRoot)
    {
        if (!string.IsNullOrWhiteSpace(config.ConsumetTargetLibraryPath) && Directory.Exists(config.ConsumetTargetLibraryPath))
            return config.ConsumetTargetLibraryPath;
        if (!string.Equals(config.ConsumetIntegrationMode, "Integrated", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(storageRoot);
            return storageRoot;
        }
        var primaryRoot = AnimeStorageLinker.ResolveTargetTvLibraryRoot(config, _libraryManager);
        if (!string.IsNullOrWhiteSpace(primaryRoot)) return primaryRoot;
        Directory.CreateDirectory(storageRoot);
        return storageRoot;
    }

    private async Task<string?> ResolveWatchStreamUrlAsync(string watchApiUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var res = await SendWithRetryAsync(watchApiUrl, maxAttempts: 3, cancellationToken).ConfigureAwait(false);
            if (res == null || !res.IsSuccessStatusCode) return null;
            var json = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var watch = JsonSerializer.Deserialize<ConsumetWatchResponse>(json);
            if (watch?.Sources == null || watch.Sources.Count == 0) return null;
            var primary = watch.Sources.FirstOrDefault(s => string.Equals(s.Quality, "auto", StringComparison.OrdinalIgnoreCase) || string.Equals(s.Quality, "default", StringComparison.OrdinalIgnoreCase))
                       ?? watch.Sources.FirstOrDefault(s => s.IsM3U8)
                       ?? watch.Sources[0];
            return primary.Url;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Could not resolve stream URL from Consumet {Url}", watchApiUrl); return null; }
    }

    private async Task<string?> ResolveOrReadEpisodeUrlAsync(
        string strmFile,
        string episodeId,
        string baseUrl,
        string provider,
        string? publicServerUrl,
        CancellationToken cancellationToken)
    {
        string? streamUrl = null;
        var dubCandidate = strmFile.Replace(".strm", " - [English (Dub)].strm", StringComparison.OrdinalIgnoreCase);
        var readTarget = File.Exists(strmFile) ? strmFile : (File.Exists(dubCandidate) ? dubCandidate : null);
        if (readTarget != null)
        {
            var existingUrl = (await File.ReadAllTextAsync(readTarget, cancellationToken).ConfigureAwait(false)).Trim();
            if (!string.IsNullOrWhiteSpace(existingUrl))
            {
                streamUrl = System.Text.RegularExpressions.Regex.Replace(existingUrl, @"[?&]category=(?:sub|dub)$", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!StrmUrlMatchesEpisode(streamUrl, episodeId))
                {
                    _logger.LogInformation("Stale episode id in {File}; re-resolving episode {EpisodeId}.", readTarget, episodeId);
                    streamUrl = null;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            var watchUrl = $"{baseUrl}anime/{provider}/watch/{Uri.EscapeDataString(episodeId)}";
            streamUrl = await ResolveWatchStreamUrlAsync(watchUrl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(streamUrl) &&
                baseUrl.Contains("consumet-proxy", StringComparison.OrdinalIgnoreCase))
            {
                streamUrl = $"{baseUrl}anime/{provider}/stream/{Uri.EscapeDataString(episodeId)}/master.m3u8";
            }
        }

        return string.IsNullOrWhiteSpace(streamUrl)
            ? null
            : RewriteToSeekableMkvUrl(streamUrl, publicServerUrl);
    }

    /// <summary>
    /// Returns true when an existing .strm URL still points at the given Consumet episode id.
    /// Upstream providers rotate episode ids, so stale pointers must be re-resolved instead of reused forever.
    /// </summary>
    internal static bool StrmUrlMatchesEpisode(string? streamUrl, string episodeId)
    {
        if (string.IsNullOrWhiteSpace(streamUrl) || string.IsNullOrWhiteSpace(episodeId))
        {
            return false;
        }

        if (!Uri.TryCreate(streamUrl, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var match = System.Text.RegularExpressions.Regex.Match(
            streamUrl,
            @"consumet/[^/]+/(?<id>[^/?]+)\.mkv",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            match = System.Text.RegularExpressions.Regex.Match(
                streamUrl,
                @"/stream/(?<id>[^/?]+)/master\.m3u8",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        if (!match.Success)
        {
            return !streamUrl.Contains("consumet", StringComparison.OrdinalIgnoreCase) &&
                   !streamUrl.Contains("/stream/", StringComparison.OrdinalIgnoreCase);
        }

        var matchedId = Uri.UnescapeDataString(match.Groups["id"].Value);
        return string.Equals(matchedId, episodeId, StringComparison.OrdinalIgnoreCase);
    }

    internal static string StripCrypticHexSuffix(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        return System.Text.RegularExpressions.Regex.Replace(
            title.Trim(),
            @"\s+(?=[0-9a-f]*\d)[0-9a-f]{5}(?:\s+\d+)?$",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
    }

    private bool IsDismissedByAnyUser(string title)
    {
        if (_dismissalStore == null || string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var key = Services.Recommendations.AiRecommendationService.NormalizeTitleKey(title);
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        return _dismissalStore.GetAllDismissedTitles()
            .Any(d => string.Equals(
                Services.Recommendations.AiRecommendationService.NormalizeTitleKey(d),
                key,
                StringComparison.OrdinalIgnoreCase));
    }

    private static void PruneEmptySeasonAndShowDir(string seasonDir, string showDir, string matchedRealShowDir)
    {
        try
        {
            if (Directory.Exists(seasonDir) &&
                !Directory.EnumerateFiles(seasonDir, "*.strm").Any() &&
                ConsumetEpisodeFallbackEnricher.GetSeasonRealVideoEpisodes(seasonDir).Count == 0)
            {
                var seasonNfo = Path.Combine(seasonDir, "season.nfo");
                if (File.Exists(seasonNfo)) File.Delete(seasonNfo);
                if (!Directory.EnumerateFileSystemEntries(seasonDir).Any())
                {
                    Directory.Delete(seasonDir);
                }
            }

            if (Directory.Exists(showDir) &&
                !string.Equals(showDir, matchedRealShowDir, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(matchedRealShowDir) &&
                !Directory.EnumerateFiles(showDir, "*.strm", SearchOption.AllDirectories).Any() &&
                !Directory.EnumerateFiles(showDir, "*.mkv", SearchOption.AllDirectories).Any() &&
                !Directory.EnumerateFiles(showDir, "*.mp4", SearchOption.AllDirectories).Any())
            {
                Directory.Delete(showDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient lock
        }
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string EnsureTrailingSlash(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "http://127.0.0.1:3000/";
        return url.EndsWith('/') ? url : url + "/";
    }

    private static bool IsChineseDonghua(BaseItem item)
    {
        var name = (item is Episode ep ? ep.SeriesName ?? ep.Series?.Name : item.Name) ?? string.Empty;
        return name.Contains("King's Avatar", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Quanzhi", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Battle Through the Heavens", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Martial Universe", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Versatile Mage", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Fox Spirit Matchmaker", StringComparison.OrdinalIgnoreCase);
    }

    private void RegisterNextEpisodeForPrefetch(BaseItem item, string strmUrl, PluginConfiguration? cfg)
    {
        if (cfg?.EnableNextEpisodePrefetch == false || item is not Episode ep)
        {
            return;
        }

        var curMatch = System.Text.RegularExpressions.Regex.Match(strmUrl, @"/AnimeKai/(?:Stream/consumet|ConsumetHls)/([^/]+)/([^/?]+)(?:\.mkv|/master\.m3u8)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!curMatch.Success)
        {
            return;
        }

        try
        {
            var (curSeason, curNum) = ResolveSeasonAndEpisode(ep);
            if (curNum <= 0)
            {
                return;
            }

            string? nextStrmPath = null;
            if (ep.SeriesId != Guid.Empty)
            {
                var siblings = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    AncestorIds = new[] { ep.SeriesId },
                    IncludeItemTypes = new[] { Jellyfin.Data.Enums.BaseItemKind.Episode },
                    Recursive = true
                });

                var candidates = siblings
                    .OfType<Episode>()
                    .Where(e => !string.IsNullOrWhiteSpace(e.Path) && e.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
                    .Select(e =>
                    {
                        var (s, n) = ResolveSeasonAndEpisode(e);
                        return new PrefetchCandidate(
                            e.Path!,
                            s,
                            n,
                            e.AirsBeforeSeasonNumber,
                            e.AirsBeforeEpisodeNumber,
                            e.AirsAfterSeasonNumber);
                    });

                nextStrmPath = SelectNextPrefetchStrmPath(
                    candidates,
                    curSeason,
                    curNum,
                    ep.AirsBeforeSeasonNumber,
                    ep.AirsBeforeEpisodeNumber,
                    ep.AirsAfterSeasonNumber);
            }

            if (string.IsNullOrWhiteSpace(nextStrmPath) && !string.IsNullOrWhiteSpace(ep.Path))
            {
                nextStrmPath = FindNextStrmOnDisk(ep.Path, curSeason, curNum);
            }

            if (string.IsNullOrWhiteSpace(nextStrmPath) || !File.Exists(nextStrmPath))
            {
                return;
            }

            var nextStrmUrl = File.ReadAllText(nextStrmPath).Trim();
            var nextMatch = System.Text.RegularExpressions.Regex.Match(nextStrmUrl, @"/AnimeKai/(?:Stream/consumet|ConsumetHls)/([^/]+)/([^/?]+)(?:\.mkv|/master\.m3u8)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!nextMatch.Success)
            {
                return;
            }

            var ytMatch = System.Text.RegularExpressions.Regex.Match(nextStrmUrl, @"[?&]ytDub=([^&]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            MkvDualAudioHelper.RegisterNextEpisode(
                Uri.UnescapeDataString(curMatch.Groups[1].Value),
                Uri.UnescapeDataString(curMatch.Groups[2].Value),
                Uri.UnescapeDataString(nextMatch.Groups[1].Value),
                Uri.UnescapeDataString(nextMatch.Groups[2].Value),
                ytMatch.Success ? Uri.UnescapeDataString(ytMatch.Groups[1].Value) : null);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not register next episode prefetch for {Series} S{S:D2}E{E:D2}", ep.SeriesName, ep.ParentIndexNumber ?? 1, ep.IndexNumber);
        }
    }

    internal static (int Season, int Episode) ResolveSeasonAndEpisode(Episode ep)
    {
        var season = ep.ParentIndexNumber ?? -1;
        var num = ep.IndexNumber ?? 0;
        if (!string.IsNullOrWhiteSpace(ep.Path))
        {
            var m = System.Text.RegularExpressions.Regex.Match(ep.Path, @"S(\d{1,2})E(\d{1,3})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
            {
                if (season < 0 && int.TryParse(m.Groups[1].Value, out var ps)) season = ps;
                if (num <= 0 && int.TryParse(m.Groups[2].Value, out var pe)) num = pe;
            }
            else if (season < 0)
            {
                var sm = System.Text.RegularExpressions.Regex.Match(ep.Path, @"Season\s*0*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (sm.Success && int.TryParse(sm.Groups[1].Value, out var ps)) season = ps;
            }
        }

        return (season >= 0 ? season : 1, num);
    }

    public readonly record struct PrefetchCandidate(
        string Path,
        int Season,
        int Episode,
        int? AirsBeforeSeason = null,
        int? AirsBeforeEpisode = null,
        int? AirsAfterSeason = null);

    public static string? SelectNextPrefetchStrmPath(
        IEnumerable<(string Path, int Season, int Episode)> candidates,
        int curSeason,
        int curNum)
    {
        return SelectNextPrefetchStrmPath(
            candidates.Select(c => new PrefetchCandidate(c.Path, c.Season, c.Episode)),
            curSeason,
            curNum);
    }

    public static string? SelectNextPrefetchStrmPath(
        IEnumerable<PrefetchCandidate> candidates,
        int curSeason,
        int curNum,
        int? curAirsBeforeSeason = null,
        int? curAirsBeforeEpisode = null,
        int? curAirsAfterSeason = null)
    {
        var curKey = GetEffectivePlaybackKey(curSeason, curNum, curAirsBeforeSeason, curAirsBeforeEpisode, curAirsAfterSeason);
        var isUnplacedSpecial = curSeason == 0 && !(curAirsBeforeSeason > 0) && !(curAirsAfterSeason > 0);
        return candidates
            .Where(c => c.Episode > 0)
            .Where(c => !isUnplacedSpecial || c.Season == 0)
            .Select(c => (Candidate: c, Key: GetEffectivePlaybackKey(c.Season, c.Episode, c.AirsBeforeSeason, c.AirsBeforeEpisode, c.AirsAfterSeason)))
            .Where(x => x.Key.CompareTo(curKey) > 0)
            .OrderBy(x => x.Key)
            .Select(x => x.Candidate.Path)
            .FirstOrDefault();
    }

    private static (int EffSeason, int EffEpisode, int SubOrder, int OrigSeason, int OrigEpisode) GetEffectivePlaybackKey(
        int season,
        int episode,
        int? airsBeforeSeason,
        int? airsBeforeEpisode,
        int? airsAfterSeason)
    {
        if (season == 0)
        {
            if (airsBeforeSeason is > 0)
            {
                return (airsBeforeSeason.Value, airsBeforeEpisode ?? 1, 0, 0, episode);
            }

            if (airsAfterSeason is > 0)
            {
                return (airsAfterSeason.Value, int.MaxValue, 2, 0, episode);
            }

            return (0, episode, 1, 0, episode);
        }

        return (season, episode, 1, season, episode);
    }

    public static string? FindNextStrmOnDisk(string currentStrmPath, int curSeason, int curNum)
    {
        var seasonDir = Path.GetDirectoryName(currentStrmPath);
        var showDir = !string.IsNullOrWhiteSpace(seasonDir) ? Path.GetDirectoryName(seasonDir) : null;
        if (string.IsNullOrWhiteSpace(showDir) || !Directory.Exists(showDir))
        {
            return null;
        }

        var candidates = new List<PrefetchCandidate>();
        foreach (var dir in Directory.EnumerateDirectories(showDir))
        {
            var dirName = Path.GetFileName(dir);
            var sm = System.Text.RegularExpressions.Regex.Match(dirName, @"^Season\s*0*(\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!sm.Success || !int.TryParse(sm.Groups[1].Value, out var dirSeason))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.strm"))
            {
                var em = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(file), @"S(\d{1,2})E(\d{1,3})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                int fs;
                int fe;
                if (em.Success &&
                    int.TryParse(em.Groups[1].Value, out fs) &&
                    int.TryParse(em.Groups[2].Value, out fe))
                {
                    // parsed
                }
                else
                {
                    var epOnly = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(file), @"(?:^|\D)(\d{1,3})(?:\D|$)");
                    if (!epOnly.Success || !int.TryParse(epOnly.Groups[1].Value, out fe))
                    {
                        continue;
                    }

                    fs = dirSeason;
                }

                var (beforeSeason, beforeEp, afterSeason) = fs == 0 ? ReadSpecialPlacementFromNfo(file) : (null, null, null);
                candidates.Add(new PrefetchCandidate(file, fs, fe, beforeSeason, beforeEp, afterSeason));
            }
        }

        var (curBeforeSeason, curBeforeEp, curAfterSeason) = curSeason == 0 ? ReadSpecialPlacementFromNfo(currentStrmPath) : (null, null, null);
        return SelectNextPrefetchStrmPath(candidates, curSeason, curNum, curBeforeSeason, curBeforeEp, curAfterSeason);
    }

    private static (int? AirsBeforeSeason, int? AirsBeforeEpisode, int? AirsAfterSeason) ReadSpecialPlacementFromNfo(string strmPath)
    {
        try
        {
            var nfoPath = Path.ChangeExtension(strmPath, ".nfo");
            if (!File.Exists(nfoPath))
            {
                return (null, null, null);
            }

            var text = File.ReadAllText(nfoPath);
            int? ParseTag(string tag)
            {
                var m = System.Text.RegularExpressions.Regex.Match(text, $@"<{tag}>\s*(\d+)\s*</{tag}>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
            }

            return (ParseTag("airsbefore_season"), ParseTag("airsbefore_episode"), ParseTag("airsafter_season"));
        }
        catch (IOException)
        {
            return (null, null, null);
        }
    }
}
