using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetEpisodeFallbackEnricher
{
    private static async Task<string?> LookupTvMazeShowIdAsync(HttpClient httpClient, string url, CancellationToken ct)
    {
        using var resp = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var idVal) && idVal > 0
            ? idVal.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    private static async Task TryEnrichFromJikanEpisodesAsync(
        HttpClient httpClient,
        Dictionary<int, EnrichedEpisodeMeta> episodes,
        int malId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            for (var page = 1; page <= 3; page++)
            {
                using var resp = await httpClient.GetAsync($"https://api.jikan.moe/v4/anime/{malId}/episodes?page={page}", cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    break;
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (!doc.RootElement.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
                {
                    break;
                }

                foreach (var epEl in dataEl.EnumerateArray())
                {
                    if (!epEl.TryGetProperty("mal_id", out var idEl) || !idEl.TryGetInt32(out var epNum) || epNum <= 0)
                    {
                        continue;
                    }

                    var title = epEl.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString()?.Trim() : null;
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = epEl.TryGetProperty("title_romanji", out var rEl) && rEl.ValueKind == JsonValueKind.String ? rEl.GetString()?.Trim() : null;
                    }

                    var aired = epEl.TryGetProperty("aired", out var aEl) && aEl.ValueKind == JsonValueKind.String ? aEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(aired) && aired.Length >= 10)
                    {
                        aired = aired[..10];
                    }

                    double? score = epEl.TryGetProperty("score", out var sEl) && sEl.TryGetDouble(out var sc) && sc > 0 ? Math.Round(sc * 2.0, 1) : null;
                    MergeEpisodeMeta(episodes, epNum, title, null, aired, null, score);
                }

                var hasNext = doc.RootElement.TryGetProperty("pagination", out var pEl) &&
                              pEl.TryGetProperty("has_next_page", out var hnEl) &&
                              hnEl.ValueKind == JsonValueKind.True;
                if (!hasNext)
                {
                    break;
                }

                await Task.Delay(350, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Jikan episode fallback failed for MAL {MalId}", malId);
        }
    }

    private static void MergeEpisodeMeta(
        Dictionary<int, EnrichedEpisodeMeta> episodes,
        int epNum,
        string? title,
        string? overview,
        string? airDate,
        string? imageUrl,
        double? rating)
    {
        if (!episodes.TryGetValue(epNum, out var existing))
        {
            episodes[epNum] = new EnrichedEpisodeMeta(title, overview, airDate, imageUrl, rating);
            return;
        }

        var mergedTitle = !string.IsNullOrWhiteSpace(existing.Title) && !Services.AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(existing.Title)
            ? existing.Title
            : (!string.IsNullOrWhiteSpace(title) ? title : existing.Title);
        var mergedOverview = !string.IsNullOrWhiteSpace(existing.Overview) ? existing.Overview : overview;
        var mergedAirDate = !string.IsNullOrWhiteSpace(existing.AirDate) ? existing.AirDate : airDate;
        var mergedImage = !string.IsNullOrWhiteSpace(existing.ImageUrl) ? existing.ImageUrl : imageUrl;
        var mergedRating = existing.Rating ?? rating;

        episodes[epNum] = new EnrichedEpisodeMeta(mergedTitle, mergedOverview, mergedAirDate, mergedImage, mergedRating);
    }

    private static readonly string[] RealVideoExtensions = { ".mkv", ".mp4", ".avi", ".m4v", ".ts", ".webm" };

    internal static HashSet<(int Season, int Episode)> GetSeasonRealVideoEpisodes(string seasonDir)
    {
        var result = new HashSet<(int, int)>();
        if (string.IsNullOrWhiteSpace(seasonDir) || !Directory.Exists(seasonDir))
        {
            return result;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(seasonDir))
            {
                var ext = Path.GetExtension(file);
                if (!RealVideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var m = Regex.Match(Path.GetFileName(file), @"S0*(?<s >\d+)E0*(?<e>\d+)(?!\d)".Replace(" ", string.Empty), RegexOptions.IgnoreCase);
                if (m.Success &&
                    int.TryParse(m.Groups["s"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sNum) &&
                    int.TryParse(m.Groups["e"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var eNum))
                {
                    result.Add((sNum, eNum));
                }
            }
        }
        catch (IOException)
        {
            // Ignore transient FUSE/rclone mount errors so sync remains independent of Google Drive availability.
        }

        return result;
    }

    internal static bool HasRealVideoFileForEpisode(string seasonDir, int seasonNumber, int episodeNumber)
    {
        if (string.IsNullOrWhiteSpace(seasonDir) || !Directory.Exists(seasonDir))
        {
            return false;
        }

        var epPattern = new Regex($@"S0*{seasonNumber}E0*{episodeNumber}(?!\d)", RegexOptions.IgnoreCase);
        foreach (var file in Directory.EnumerateFiles(seasonDir))
        {
            var ext = Path.GetExtension(file);
            if (RealVideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) &&
                epPattern.IsMatch(Path.GetFileName(file)))
            {
                return true;
            }
        }

        return false;
    }

    internal static void CleanupDuplicateEpisodeFiles(
        string seasonDir,
        int seasonNumber,
        int episodeNumber,
        string keepFileNameBase,
        bool splitMulti)
    {
        if (string.IsNullOrWhiteSpace(seasonDir) || !Directory.Exists(seasonDir))
        {
            return;
        }

        var epPattern = new Regex(
            $@"S0*{seasonNumber}E0*{episodeNumber}(?!\d)",
            RegexOptions.IgnoreCase);

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (splitMulti)
        {
            var dubRaw = $"{keepFileNameBase} - [English (Dub)]";
            var subRaw = $"{keepFileNameBase} - [Japanese (Sub)]";
            allowed.Add($"{dubRaw}.strm");
            allowed.Add($"{subRaw}.strm");
            allowed.Add($"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(dubRaw, hasDub: true, hasSub: true)}.strm");
            allowed.Add($"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(subRaw, hasDub: false, hasSub: true)}.strm");
        }
        else
        {
            allowed.Add($"{keepFileNameBase}.strm");
            allowed.Add($"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(keepFileNameBase, hasDub: true, hasSub: true)}.strm");
            allowed.Add($"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(keepFileNameBase, hasDub: false, hasSub: true)}.strm");
            allowed.Add($"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(keepFileNameBase, hasDub: true, hasSub: false)}.strm");
        }

        foreach (var strm in Directory.EnumerateFiles(seasonDir, "*.strm"))
        {
            var name = Path.GetFileName(strm);
            if (!epPattern.IsMatch(name) || allowed.Contains(name))
            {
                continue;
            }

            // Never delete federated Emby episode pointers.
            if (name.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(strm);
                var nfo = Path.ChangeExtension(strm, ".nfo");
                if (File.Exists(nfo)) File.Delete(nfo);
                var thumb = Path.Combine(seasonDir, Path.GetFileNameWithoutExtension(strm) + "-thumb.jpg");
                if (File.Exists(thumb)) File.Delete(thumb);
            }
            catch (Exception)
            {
                // Ignore transient file lock; next sync will retry.
            }
        }
    }

    /// <summary>
    /// Removes stale duplicate movie pointers (.strm + sibling .nfo) from a movie folder so only the
    /// canonical file name stays behind. Raw provider titles and slug-based names otherwise accumulate
    /// one extra copy on every sync and show up as duplicate movies in Jellyfin.
    /// </summary>
    internal static void CleanupDuplicateMovieFiles(string movieDir, string keepFileNameBase)
    {
        if (string.IsNullOrWhiteSpace(movieDir) || string.IsNullOrWhiteSpace(keepFileNameBase) || !Directory.Exists(movieDir))
        {
            return;
        }

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"{keepFileNameBase}.strm",
            $"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(keepFileNameBase, hasDub: true, hasSub: true)}.strm",
            $"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(keepFileNameBase, hasDub: false, hasSub: true)}.strm",
            $"{Services.StrmNamingHelper.BuildTaggedStrmBaseName(keepFileNameBase, hasDub: true, hasSub: false)}.strm",
            $"{keepFileNameBase} - [English (Dub)].strm",
            $"{keepFileNameBase} - [Japanese (Sub)].strm",
            $"{Services.StrmNamingHelper.BuildTaggedStrmBaseName($"{keepFileNameBase} - [English (Dub)]", hasDub: true, hasSub: true)}.strm",
            $"{Services.StrmNamingHelper.BuildTaggedStrmBaseName($"{keepFileNameBase} - [Japanese (Sub)]", hasDub: false, hasSub: true)}.strm",
            "movie.strm",
            "trailer.strm"
        };

        foreach (var strm in Directory.EnumerateFiles(movieDir, "*.strm"))
        {
            var name = Path.GetFileName(strm);
            if (allowed.Contains(name) || name.Contains("[EmbyMovie-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(strm);
                var nfo = Path.ChangeExtension(strm, ".nfo");
                if (File.Exists(nfo)) File.Delete(nfo);
            }
            catch (Exception)
            {
                // Ignore transient file lock; next sync will retry.
            }
        }
    }

    private static string NormalizeKey(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}
