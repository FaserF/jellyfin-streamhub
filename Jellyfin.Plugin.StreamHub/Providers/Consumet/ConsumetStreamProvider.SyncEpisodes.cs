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
    private async Task<int> SyncSeasonEpisodesAsync(
        PluginConfiguration config,
        string baseUrl,
        string provider,
        ConsumetAnimeInfo info,
        EnrichedSeriesMeta? enriched,
        string showTitle,
        string displayShowTitle,
        string safeTitle,
        string showPlot,
        string? showPoster,
        int seasonNumber,
        int episodeOffset,
        bool hasDub,
        string targetShowDir,
        (Dictionary<string, string> Exact, Dictionary<string, string> Tokens) tvDirIndex,
        CancellationToken cancellationToken)
    {
        if (info.Episodes is null || info.Episodes.Count == 0)
        {
            return 0;
        }

        var totalSynced = 0;
                    var seasonFolder = $"Season {seasonNumber:D2}";
                    var targetSeasonDir = Path.Combine(targetShowDir, seasonFolder);
                    Directory.CreateDirectory(targetSeasonDir);
                    var writeDir = targetSeasonDir;
                    var seasonRealVideos = ConsumetEpisodeFallbackEnricher.GetSeasonRealVideoEpisodes(writeDir);
                    var matchedRealShowDir = ResolveShowDir("/data/tv", safeTitle, tvDirIndex);
                    if (Directory.Exists(matchedRealShowDir) &&
                        !string.Equals(matchedRealShowDir, targetShowDir, StringComparison.OrdinalIgnoreCase))
                    {
                        var realSeasonDir = Path.Combine(matchedRealShowDir, seasonFolder);
                        foreach (var realEp in ConsumetEpisodeFallbackEnricher.GetSeasonRealVideoEpisodes(realSeasonDir))
                        {
                            seasonRealVideos.Add(realEp);
                        }
                    }

                    var seenEpisodes = new HashSet<int>();
                    var epIndex = 0;
                    foreach (var ep in info.Episodes)
                    {
                        epIndex++;
                        cancellationToken.ThrowIfCancellationRequested();
                        var rawEpNum = (ep.Number <= 0 && seasonNumber >= 1) ? epIndex : ep.Number;
                        if (!seenEpisodes.Add(rawEpNum))
                        {
                            continue;
                        }

                        var rawEpTitle = string.IsNullOrWhiteSpace(ep.Title) ? $"Episode {rawEpNum}" : ep.Title;
                        var effectiveEpNum = rawEpNum + episodeOffset;
                        EnrichedEpisodeMeta? epMeta = null;
                        if (enriched?.Episodes.TryGetValue(rawEpNum, out epMeta) != true && effectiveEpNum != rawEpNum)
                        {
                            enriched?.Episodes.TryGetValue(effectiveEpNum, out epMeta);
                        }

                        var epTitle = !string.IsNullOrWhiteSpace(epMeta?.Title) ? epMeta!.Title : rawEpTitle;
                        var fileNameTitle = AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(rawEpTitle, displayShowTitle) && !string.IsNullOrWhiteSpace(epMeta?.Title)
                            ? epMeta!.Title
                            : rawEpTitle;
                        var cleanFileTitle = Sanitize(fileNameTitle).TrimEnd('-', ' ');
                        var fileNameBase = string.IsNullOrWhiteSpace(cleanFileTitle)
                            ? $"{safeTitle} - S{seasonNumber:D2}E{effectiveEpNum:D2}"
                            : $"{safeTitle} - S{seasonNumber:D2}E{effectiveEpNum:D2} - {cleanFileTitle}";

                        var strmFile = Path.Combine(writeDir, $"{fileNameBase}.strm");
                        var nfoFile = Path.Combine(writeDir, $"{fileNameBase}.nfo");

                        if (seasonRealVideos.Contains((seasonNumber, effectiveEpNum)))
                        {
                            ConsumetEpisodeFallbackEnricher.CleanupDuplicateEpisodeFiles(writeDir, seasonNumber, effectiveEpNum, "__none__", false);
                            continue;
                        }

                        var streamUrl = await ResolveOrReadEpisodeUrlAsync(strmFile, ep.Id, baseUrl, provider, config.PublicServerUrl, cancellationToken).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(streamUrl))
                        {
                            continue;
                        }

                        await ConsumetMetadataEnricher.WriteMultiVersionStrmAsync(writeDir, fileNameBase, streamUrl, hasDub, cancellationToken).ConfigureAwait(false);
                        ConsumetEpisodeFallbackEnricher.CleanupDuplicateEpisodeFiles(writeDir, seasonNumber, effectiveEpNum, fileNameBase, hasDub && config.EnableMultiVersionFiles);

                        var splitMulti = hasDub && config.EnableMultiVersionFiles;
                        var dubNfo = Path.Combine(writeDir, $"{fileNameBase} - [English (Dub)].nfo");
                        var subNfo = Path.Combine(writeDir, $"{fileNameBase} - [Japanese (Sub)].nfo");
                        var targetNfoForCheck = splitMulti ? subNfo : nfoFile;
                        var existingTargetNfoText = await TryReadTextAsync(targetNfoForCheck, cancellationToken).ConfigureAwait(false);
                        var existingEpNfoIncomplete = existingTargetNfoText == null ||
                            existingTargetNfoText.Contains("<lockdata>false</lockdata>", StringComparison.OrdinalIgnoreCase) ||
                            existingTargetNfoText.Contains("<plot />", StringComparison.OrdinalIgnoreCase) ||
                            existingTargetNfoText.Contains("<plot></plot>", StringComparison.OrdinalIgnoreCase) ||
                            !existingTargetNfoText.Contains("<title>", StringComparison.OrdinalIgnoreCase);
                        var hasBetterEpMeta = epMeta != null && (!string.IsNullOrWhiteSpace(epMeta.Title) || !string.IsNullOrWhiteSpace(epMeta.Overview));
                        var epTitleIsGeneric = AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(epTitle, displayShowTitle);
                        var epPlot = !string.IsNullOrWhiteSpace(epMeta?.Overview) ? epMeta!.Overview : (ep.Description ?? showPlot);
                        var hasMeaningfulEpMeta = hasBetterEpMeta || !epTitleIsGeneric || !string.IsNullOrWhiteSpace(epPlot);
                        var needNfoWrite = hasMeaningfulEpMeta && (
                            existingTargetNfoText == null ||
                            (existingEpNfoIncomplete && (hasBetterEpMeta || enriched != null)) ||
                            (splitMulti && (!File.Exists(dubNfo) || !File.Exists(subNfo))));
                        if (needNfoWrite)
                        {
                            var existingNfoText = enriched == null
                                ? await TryReadTextAsync(nfoFile, cancellationToken).ConfigureAwait(false)
                                : null;
                            var epNfo = existingNfoText
                                ?? AnimeStorageLinker.BuildEpisodeNfo(
                                    epTitle,
                                    displayShowTitle,
                                    seasonNumber,
                                    effectiveEpNum,
                                    epPlot,
                                    !string.IsNullOrWhiteSpace(epMeta?.ImageUrl) ? epMeta!.ImageUrl : (ep.Image ?? showPoster),
                                    rating: epMeta?.Rating ?? enriched?.Rating,
                                    aired: epMeta?.AirDate);

                            if (splitMulti)
                            {
                                await AnimeStorageLinker.WriteIfChangedAsync(dubNfo, epNfo, cancellationToken).ConfigureAwait(false);
                                await AnimeStorageLinker.WriteIfChangedAsync(subNfo, epNfo, cancellationToken).ConfigureAwait(false);
                                if (File.Exists(nfoFile)) File.Delete(nfoFile);
                            }
                            else
                            {
                                await AnimeStorageLinker.WriteIfChangedAsync(nfoFile, epNfo, cancellationToken).ConfigureAwait(false);
                                if (File.Exists(dubNfo)) File.Delete(dubNfo);
                                if (File.Exists(subNfo)) File.Delete(subNfo);
                            }
                        }

                        totalSynced++;
                    }

                    PruneEmptySeasonAndShowDir(writeDir, targetShowDir, matchedRealShowDir);
                    var notifyPath = Directory.Exists(targetShowDir) ? targetShowDir : Path.GetDirectoryName(targetShowDir);
                    if (!string.IsNullOrWhiteSpace(notifyPath))
                    {
                        _libraryMonitor?.ReportFileSystemChanged(notifyPath);
                    }

                    return totalSynced;
    }

    private static async Task<string?> TryReadTextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string ResolveShowDir(string tvRoot, string title, (Dictionary<string, string> Exact, Dictionary<string, string> Tokens) tvDirIndex)
    {
        var exactRoot = Path.Combine(tvRoot, title);
        if (Directory.Exists(exactRoot)) return exactRoot;

        var norm = new string(CleanDirKey(title).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        tvDirIndex.Exact.TryGetValue(norm, out var cachedExact);
        if (cachedExact != null && cachedExact.StartsWith(tvRoot, StringComparison.OrdinalIgnoreCase))
        {
            return cachedExact;
        }

        var normTokens = StripStopWords(CleanDirKey(title));
        string? cachedTok = null;
        if (normTokens.Length >= 20)
        {
            tvDirIndex.Tokens.TryGetValue(normTokens, out cachedTok);
            if (cachedTok != null && cachedTok.StartsWith(tvRoot, StringComparison.OrdinalIgnoreCase))
            {
                return cachedTok;
            }
        }

        var exactTv = Path.Combine("/data/tv", title);
        if (Directory.Exists(exactTv)) return exactTv;
        if (cachedExact != null) return cachedExact;
        if (cachedTok != null) return cachedTok;
        return exactRoot;
    }

    private static string ResolveMovieDir(string moviesRoot, string title)
    {
                        var exact = Path.Combine(moviesRoot, title);
                        if (Directory.Exists(exact) || !Directory.Exists(moviesRoot)) return exact;
                        var norm = new string(title.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                        foreach (var dir in Directory.EnumerateDirectories(moviesRoot))
                        {
                            var name = Path.GetFileName(dir);
                            var nameNoYear = System.Text.RegularExpressions.Regex.Replace(name, @"\s*\(\d{4}\)\s*$", string.Empty);
                            var dirNorm = new string(nameNoYear.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                            if (dirNorm == norm) return dir;
                        }
                        return exact;
    }

    private static bool IsMainNfoIncomplete(string nfo)
    {
                        if (!File.Exists(nfo))
                        {
                            return true;
                        }

                        var txt = File.ReadAllText(nfo);
                        var isTvShow = Path.GetFileName(nfo).Equals("tvshow.nfo", StringComparison.OrdinalIgnoreCase);
                        return string.IsNullOrWhiteSpace(txt) ||
                               txt.Contains("Streamed via ", StringComparison.OrdinalIgnoreCase) ||
                               txt.Contains("<plot />", StringComparison.OrdinalIgnoreCase) ||
                               txt.Contains("<plot></plot>", StringComparison.OrdinalIgnoreCase) ||
                               txt.Contains("<lockdata>false</lockdata>", StringComparison.OrdinalIgnoreCase) ||
                               (isTvShow && !txt.Contains("<year>", StringComparison.OrdinalIgnoreCase)) ||
                               (!txt.Contains("<imdbid>", StringComparison.OrdinalIgnoreCase) &&
                                !txt.Contains("<imdb_id>", StringComparison.OrdinalIgnoreCase) &&
                                !txt.Contains("<tmdbid>", StringComparison.OrdinalIgnoreCase) &&
                                !txt.Contains("type=\"imdb\"", StringComparison.OrdinalIgnoreCase) &&
                                !txt.Contains("type=\"tmdb\"", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasIncompleteEpisodeNfos(string tvDir, int sNum)
    {
                        var sDir = Path.Combine(tvDir, $"Season {sNum:D2}");
                        if (!Directory.Exists(sDir))
                        {
                            return true;
                        }

                        var strms = Directory.GetFiles(sDir, "*.strm");
                        if (strms.Length == 0)
                        {
                            return true;
                        }

                        foreach (var strm in strms)
                        {
                            var epNfo = Path.ChangeExtension(strm, ".nfo");
                            if (!File.Exists(epNfo))
                            {
                                return true;
                            }

                            var txt = File.ReadAllText(epNfo);
                            if (string.IsNullOrWhiteSpace(txt) ||
                                txt.Contains("<lockdata>false</lockdata>", StringComparison.OrdinalIgnoreCase) ||
                                txt.Contains("<plot />", StringComparison.OrdinalIgnoreCase) ||
                                txt.Contains("<plot></plot>", StringComparison.OrdinalIgnoreCase) ||
                                !txt.Contains("<title>", StringComparison.OrdinalIgnoreCase) ||
                                System.Text.RegularExpressions.Regex.IsMatch(txt, @"<title>\s*(?:Episode|Folge)\s+\d+\s*</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
                                (sNum >= 1 && txt.Contains("<episode>0</episode>", StringComparison.OrdinalIgnoreCase)))
                            {
                                return true;
                            }
                        }

                        return false;
    }

    private static bool CheckNeedsEnrich(string tvDir, string movieDir, int sNum, bool expectMovieHint)
    {
                        var tvNfo = Path.Combine(tvDir, "tvshow.nfo");
                        var mvNfo = Path.Combine(movieDir, "movie.nfo");
                        var mainNfo = expectMovieHint && File.Exists(mvNfo) ? mvNfo : (File.Exists(mvNfo) ? mvNfo : tvNfo);
                        if (IsMainNfoIncomplete(mainNfo))
                        {
                            return true;
                        }

                        var artDir = expectMovieHint ? movieDir : tvDir;
                        if (Directory.Exists(artDir) && !ConsumetLibraryHygieneHelper.HasValidPoster(artDir))
                        {
                            return true;
                        }

                        return !expectMovieHint && HasIncompleteEpisodeNfos(tvDir, sNum);
    }
}
