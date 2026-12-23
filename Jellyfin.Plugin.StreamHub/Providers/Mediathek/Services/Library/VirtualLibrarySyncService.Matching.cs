using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Media;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;
using static Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Library.VirtualLibraryNfoWriter;

namespace Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Library;

public partial class VirtualLibrarySyncService
{
    /// <inheritdoc />
    public async Task<int> SyncTopicAsync(string topic, string rootPath, CancellationToken cancellationToken)
    {
        var config = _configurationProvider.ConfigurationOrNull;
        var minDuration = (config?.VirtualLibrary.MinDurationMinutes ?? 10) * 60;
        var minMovieDuration = (config?.VirtualLibrary.MinMovieDurationMinutes ?? 75) * 60;

        var queryDto = new QueryFieldsDto
        {
            Query = topic
        };
        queryDto.Fields.Add(QueryFieldType.Topic);

        var query = new ApiQueryDto
        {
            Queries = new Collection<QueryFieldsDto> { queryDto },
            Size = 100
        };

        QueryResultDto result;
        try
        {
            result = await _apiClient.SearchAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch items from Mediathek for topic '{Topic}'.", topic);
            return 0;
        }

        if (result.Results.Count == 0)
        {
            return 0;
        }

        var seriesDir = Path.Combine(rootPath, "series");
        var moviesDir = Path.Combine(rootPath, "movies");

        var synced = 0;

        foreach (var item in result.Results)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var videoUrl = item.GetVideoByQuality(3)?.Url;
            if (item.Duration < TimeSpan.FromSeconds(minDuration) || string.IsNullOrWhiteSpace(videoUrl))
            {
                continue;
            }

            var videoInfo = _videoParser.ParseVideoInfo(item.Topic, item.Title);

            var allowAd = config?.SubscriptionDefaults.AccessibilitySettings?.AllowAudioDescription == true;
            var allowSign = config?.SubscriptionDefaults.AccessibilitySettings?.AllowSignLanguage == true;

            if (AccessibilityFilterHelper.ShouldFilterOut(item.Title, videoInfo, allowAd, allowSign))
            {
                continue;
            }

            if (videoInfo?.IsTrailer == true || videoInfo?.IsInterview == true)
            {
                continue;
            }

            var isPopularSeries = _activeTopics.Contains(item.Topic);
            var seasonNum = videoInfo?.SeasonNumber;
            var episodeNum = videoInfo?.EpisodeNumber ?? videoInfo?.AbsoluteEpisodeNumber;
            if (!seasonNum.HasValue && (isPopularSeries || videoInfo?.IsShow == true) && episodeNum.HasValue)
            {
                seasonNum = 1;
            }

            if (seasonNum.HasValue && episodeNum.HasValue)
            {
                var sVal = seasonNum.Value;
                var eVal = episodeNum.Value;

                // Series Episode
                var showTitle = SanitizePath(CleanTitlePunctuation(item.Topic));

                // Skip series that are already present in primary local TV libraries (merging handles them directly)
                if (config != null && IsSeriesLocallyPresent(showTitle, config))
                {
                    continue;
                }

                var showDir = Path.Combine(seriesDir, showTitle);
                var seasonDir = Path.Combine(showDir, $"Season {sVal:D2}");
                Directory.CreateDirectory(seasonDir);

                // Write tvshow.nfo if missing
                var tvshowNfo = Path.Combine(showDir, "tvshow.nfo");
                if (!File.Exists(tvshowNfo))
                {
                    var showNfoContent = BuildSeriesNfo(CleanTitlePunctuation(item.Topic), item.Description);
                    await File.WriteAllTextAsync(tvshowNfo, showNfoContent, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                }

                var epCleanTitle = CleanTitlePunctuation(videoInfo?.Title ?? item.Title);
                var fileName = $"{showTitle} - S{sVal:D2}E{eVal:D2} - {SanitizePath(epCleanTitle)}";
                var strmPath = Path.Combine(seasonDir, $"{fileName}.strm");
                var nfoPath = Path.Combine(seasonDir, $"{fileName}.nfo");

                if (await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(strmPath, videoUrl, _logger, cancellationToken).ConfigureAwait(false))
                {
                    var epNfo = BuildEpisodeNfo(epCleanTitle, item.Description, sVal, eVal, item.Timestamp.DateTime, videoUrl);
                    await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(nfoPath, epNfo, _logger, cancellationToken).ConfigureAwait(false);
                    synced++;
                }
            }
            else if (isPopularSeries || videoInfo?.IsShow == true)
            {
                // Unnumbered episode belonging to a known series topic -> keep in series/
                var showTitle = SanitizePath(CleanTitlePunctuation(item.Topic));
                if (config != null && IsSeriesLocallyPresent(showTitle, config))
                {
                    continue;
                }

                var showDir = Path.Combine(seriesDir, showTitle);
                var seasonDir = Path.Combine(showDir, "Season 01");
                Directory.CreateDirectory(seasonDir);

                var epCleanTitle = CleanTitlePunctuation(videoInfo?.Title ?? item.Title);
                var fileName = $"{showTitle} - {SanitizePath(epCleanTitle)}";
                var strmPath = Path.Combine(seasonDir, $"{fileName}.strm");
                var nfoPath = Path.Combine(seasonDir, $"{fileName}.nfo");

                if (await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(strmPath, videoUrl, _logger, cancellationToken).ConfigureAwait(false))
                {
                    var epNfo = BuildEpisodeNfo(epCleanTitle, item.Description, 1, 1, item.Timestamp.DateTime, videoUrl);
                    await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(nfoPath, epNfo, _logger, cancellationToken).ConfigureAwait(false);
                    synced++;
                }
            }
            else
            {
                // Standalone Movie / Feature
                if (config?.VirtualLibrary.CuratedPopularOnly == true && item.Duration < TimeSpan.FromSeconds(minMovieDuration))
                {
                    continue;
                }

                var (cleanTitle, year) = ParseMovieTitleAndYear(item.Title, item.Timestamp);

                // Skip if movie is already present in primary local movie libraries
                if (config != null && IsMovieLocallyPresent(cleanTitle, config))
                {
                    continue;
                }

                var movieTitle = year.HasValue ? $"{SanitizePath(cleanTitle)} ({year.Value})" : SanitizePath(cleanTitle);
                var movieFolder = Path.Combine(moviesDir, movieTitle);
                Directory.CreateDirectory(movieFolder);

                var strmPath = Path.Combine(movieFolder, $"{movieTitle}.strm");
                var nfoPath = Path.Combine(movieFolder, $"{movieTitle}.nfo");

                if (await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(strmPath, videoUrl, _logger, cancellationToken).ConfigureAwait(false))
                {
                    var movNfo = BuildMovieNfo(cleanTitle, item.Description, year, videoUrl);
                    await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(nfoPath, movNfo, _logger, cancellationToken).ConfigureAwait(false);
                    synced++;
                }
            }
        }

        _logger.LogInformation("Synced {Count} virtual items for topic '{Topic}'.", synced, topic);
        return synced;
    }

    private void CleanupLegacyMovieAndAccessibilityDirectories(string rootPath)
    {
        var dirsToScan = new[]
        {
            Path.Combine(rootPath, "movies"),
            Path.Combine(rootPath, "series")
        };

        foreach (var baseDir in dirsToScan)
        {
            if (!Directory.Exists(baseDir))
            {
                continue;
            }

            try
            {
                foreach (var dir in Directory.GetDirectories(baseDir))
                {
                    var dirName = Path.GetFileName(dir);
                    var isAccessibility = AccessibilityFilterHelper.IsAudioDescription(dirName) || AccessibilityFilterHelper.IsSignLanguage(dirName);

                    var isDirtyMovie = false;
                    if (baseDir.EndsWith("movies", StringComparison.OrdinalIgnoreCase))
                    {
                        isDirtyMovie = dirName.EndsWith(" (2026)", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.EndsWith('.') ||
                                       dirName.EndsWith('…') ||
                                       string.Equals(dirName, "Déjà - vu", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.IndexOfAny(LegacyDirtyChars) >= 0 ||
                                       dirName.Contains("(klare Sprache)", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("(Originalversion", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("- Spielfilm", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("- Fernsehfilm", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("- Kurzfilm", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("- Film,", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("| Thriller", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("| Krimi", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("| Drama", StringComparison.OrdinalIgnoreCase) ||
                                       dirName.Contains("| Komödie", StringComparison.OrdinalIgnoreCase) ||
                                       _activeTopics.Any(s => dirName.StartsWith(s + " - ", StringComparison.OrdinalIgnoreCase) || string.Equals(dirName, s, StringComparison.OrdinalIgnoreCase));
                    }

                    if (isAccessibility || isDirtyMovie)
                    {
                        try
                        {
                            Directory.Delete(dir, true);
                            _logger.LogInformation("Removed legacy dirty directory: {Path}", dir);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to remove legacy dirty directory: {Path}", dir);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error scanning for legacy directories in {Path}", baseDir);
            }
        }
    }

    private bool IsSeriesLocallyPresent(string showTitle, PluginConfiguration config)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(config.Paths.DefaultSubscriptionShowPath))
        {
            candidates.Add(config.Paths.DefaultSubscriptionShowPath);
        }

        if (!string.IsNullOrWhiteSpace(config.Paths.DefaultManualShowPath))
        {
            candidates.Add(config.Paths.DefaultManualShowPath);
        }

        var virtRoot = config.VirtualLibrary?.VirtualLibraryPath;

        if (_libraryManager != null)
        {
            try
            {
                foreach (var vf in _libraryManager.GetVirtualFolders())
                {
                    if (string.Equals(vf.CollectionType?.ToString(), "tvshows", StringComparison.OrdinalIgnoreCase) && vf.Locations != null)
                    {
                        foreach (var loc in vf.Locations)
                        {
                            if (!string.IsNullOrWhiteSpace(virtRoot) && loc.StartsWith(virtRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            candidates.Add(loc);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to query library virtual folders for series deduplication.");
            }
        }

        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            var target = Path.Combine(dir, showTitle);
            if (Directory.Exists(target))
            {
                return true;
            }

            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (string.Equals(name, showTitle, StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(showTitle + " ", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(showTitle + "(", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors
            }
        }

        return false;
    }

    private bool IsMovieLocallyPresent(string movieTitle, PluginConfiguration config)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(config.Paths.DefaultSubscriptionMoviePath))
        {
            candidates.Add(config.Paths.DefaultSubscriptionMoviePath);
        }

        if (!string.IsNullOrWhiteSpace(config.Paths.DefaultManualMoviePath))
        {
            candidates.Add(config.Paths.DefaultManualMoviePath);
        }

        var virtRoot = config.VirtualLibrary?.VirtualLibraryPath;

        if (_libraryManager != null)
        {
            try
            {
                foreach (var vf in _libraryManager.GetVirtualFolders())
                {
                    if (string.Equals(vf.CollectionType?.ToString(), "movies", StringComparison.OrdinalIgnoreCase) && vf.Locations != null)
                    {
                        foreach (var loc in vf.Locations)
                        {
                            if (!string.IsNullOrWhiteSpace(virtRoot) && loc.StartsWith(virtRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            candidates.Add(loc);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to query library virtual folders for movie deduplication.");
            }
        }

        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            var target = Path.Combine(dir, movieTitle);
            if (Directory.Exists(target))
            {
                return true;
            }

            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (string.Equals(name, movieTitle, StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(movieTitle + " ", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(movieTitle + "(", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors
            }
        }

        return false;
    }
}
