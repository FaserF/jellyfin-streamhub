using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using FaserF.Jellyfin.Common.Concurrency;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Automatically repairs local TV/Anime episodes (including [EmbyEpisode-*] STRMs inside /data/tv)
/// missing season/episode numbers, stuck locked, carrying filename-prefixed titles, poisoned with the
/// parent series IMDb ID, or missing metadata, and triggers throttled Jellyfin metadata refreshes.
/// </summary>
internal static partial class EpisodeNumberRepairHelper
{
    private const int MaxRefreshesPerRun = 400;
    private const int MaxRefreshConcurrency = 2;

    [GeneratedRegex(@"(?:^|[\s._\-\[\(])S(?<season>\d{1,2})[\s._\-]*E(?<ep>\d{1,3})(?:$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonEpisodeRx();

    internal static bool IsExternalVirtualLibraryRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('\\', '/').TrimEnd('/');
        return normalized.Contains("/emby/", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("/emby", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/silo/", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("/silo", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/youtube/", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("/youtube", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("mediathek", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryParseSeasonEpisode(string? path, out int season, out int episode)
    {
        season = 0;
        episode = 0;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fileName = Path.GetFileNameWithoutExtension(path);
        var match = SeasonEpisodeRx().Match(fileName);
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["season"].Value, out season) ||
            !int.TryParse(match.Groups["ep"].Value, out episode))
        {
            return false;
        }

        return season >= 0 && episode > 0;
    }

    internal static bool CleanEpisodeNfo(
        string nfoPath,
        int? parsedSeason,
        int? parsedEpisode,
        bool missingNumbers,
        string? seriesImdbId,
        out bool removedSeriesImdb,
        out bool strippedTitlePrefix,
        out bool modified,
        string? showTitle = null)
    {
        removedSeriesImdb = false;
        strippedTitlePrefix = false;
        modified = false;
        if (!File.Exists(nfoPath))
        {
            return false;
        }

        var doc = XDocument.Load(nfoPath);
        var root = doc.Root;
        if (root == null || !string.Equals(root.Name.LocalName, "episodedetails", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var lockEl = root.Element("lockdata");
        if (lockEl != null && string.Equals(lockEl.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            lockEl.Value = "false";
            modified = true;
        }

        if (missingNumbers && parsedSeason.HasValue && parsedEpisode.HasValue)
        {
            if (!int.TryParse(root.Element("season")?.Value?.Trim(), out _))
            {
                root.Element("season")?.Remove();
                root.Add(new XElement("season", parsedSeason.Value));
                modified = true;
            }

            if (!int.TryParse(root.Element("episode")?.Value?.Trim(), out _))
            {
                root.Element("episode")?.Remove();
                root.Add(new XElement("episode", parsedEpisode.Value));
                modified = true;
            }
        }

        var removedPoisonedTitle = false;
        foreach (var tagName in new[] { "title", "originaltitle" })
        {
            var titleEl = root.Element(tagName);
            if (titleEl == null)
            {
                continue;
            }

            var rawTitle = titleEl.Value.Trim();
            var stripped = AnimeNfoBuilder.StripEpisodeCodePrefix(rawTitle);
            if (!string.IsNullOrWhiteSpace(stripped) && !string.Equals(stripped, rawTitle, StringComparison.Ordinal))
            {
                rawTitle = stripped;
                titleEl.Value = stripped;
                strippedTitlePrefix = true;
                modified = true;
            }

            if (AnimeNfoBuilder.IsSceneFilenameTitle(rawTitle) ||
                AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(rawTitle, showTitle))
            {
                titleEl.Remove();
                strippedTitlePrefix = true;
                removedPoisonedTitle = true;
                modified = true;
            }
        }

        if (removedPoisonedTitle)
        {
            if (lockEl == null)
            {
                root.Add(new XElement("lockdata", "false"));
                modified = true;
            }
            else if (!string.Equals(lockEl.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
            {
                lockEl.Value = "false";
                modified = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(seriesImdbId))
        {
            var imdbEl = root.Element("imdbid");
            if (imdbEl != null && string.Equals(imdbEl.Value.Trim(), seriesImdbId, StringComparison.OrdinalIgnoreCase))
            {
                imdbEl.Remove();
                removedSeriesImdb = true;
                modified = true;
            }

            var uniqueImdb = root.Elements("uniqueid")
                .Where(e => string.Equals((string?)e.Attribute("type"), "imdb", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.Value.Trim(), seriesImdbId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var u in uniqueImdb)
            {
                u.Remove();
                removedSeriesImdb = true;
                modified = true;
            }
        }

        if (modified)
        {
            using var writer = new StreamWriter(nfoPath, false, new UTF8Encoding(false));
            doc.Save(writer);
        }

        return modified;
    }

    internal static async Task<int> RepairMissingEpisodeNumbersInDbAsync(
        ILibraryManager libraryManager,
        ILogger logger,
        CancellationToken cancellationToken = default,
        IProviderManager? providerManager = null,
        IDirectoryService? directoryService = null)
    {
        var repaired = 0;
        var urgentRefresh = new List<(Episode Episode, bool ReplaceAllMetadata)>();
        var highPriorityRefresh = new List<(Episode Episode, bool ReplaceAllMetadata)>();
        var normalRefresh = new List<(Episode Episode, bool ReplaceAllMetadata)>();
        var seriesImdbCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var eligibleTopParents = ResolveEligibleTopParentIds(libraryManager);
            var episodes = new List<Episode>();
            if (eligibleTopParents.Count > 0)
            {
                foreach (var rootId in eligibleTopParents)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rootEpisodes = LibraryQueryHelper.GetItemsPaged(
                        libraryManager,
                        new InternalItemsQuery
                        {
                            TopParentIds = new[] { rootId },
                            IncludeItemTypes = new[] { BaseItemKind.Episode },
                            IsVirtualItem = false,
                            Recursive = true
                        }).OfType<Episode>();
                    episodes.AddRange(rootEpisodes);
                }

                logger.LogInformation(
                    "EpisodeNumberRepairHelper scoped scan to {Roots} non-external library root(s) ({Count} episodes).",
                    eligibleTopParents.Count,
                    episodes.Count);
            }
            else
            {
                episodes = LibraryQueryHelper.GetItemsPaged(
                    libraryManager,
                    new InternalItemsQuery
                    {
                        IncludeItemTypes = new[] { BaseItemKind.Episode },
                        IsVirtualItem = false,
                        Recursive = true
                    }).OfType<Episode>().ToList();
            }

            foreach (var ep in episodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(ep.Path) ||
                    IsExternalVirtualLibraryRoot(ep.Path) ||
                    AnimeKaiNfoReader.IsFanEditPath(ep.Path))
                {
                    continue;
                }

                var missingNumbers = ep.ParentIndexNumber is null || ep.IndexNumber is null;
                var falselyLocked = ep.IsLocked;
                var hasParsed = TryParseSeasonEpisode(ep.Path, out var parsedSeason, out var parsedEpisode);
                var missingSeriesLink = ep.SeriesId == Guid.Empty;
                var missingSeasonLink = ep.SeasonId == Guid.Empty;
                Series? parentSeries = null;
                Season? parentSeason = null;
                if (missingSeriesLink || missingSeasonLink)
                {
                    TryResolveParentSeriesAndSeason(ep, libraryManager, out parentSeries, out parentSeason);
                }

                var canRepairLink = (missingSeriesLink && parentSeries != null && parentSeries.Id != Guid.Empty) ||
                                    (missingSeasonLink && parentSeason != null && parentSeason.Id != Guid.Empty);
                var showTitle = parentSeries?.Name ?? ep.SeriesName;
                var seriesImdbId = ResolveSeriesImdbId(ep, libraryManager, seriesImdbCache, parentSeries);

                var dbHasPoisonedImdb = !string.IsNullOrWhiteSpace(seriesImdbId) &&
                    ep.ProviderIds != null &&
                    ep.ProviderIds.TryGetValue(nameof(MetadataProvider.Imdb), out var epImdb) &&
                    string.Equals(epImdb?.Trim(), seriesImdbId, StringComparison.OrdinalIgnoreCase);

                var strippedName = AnimeNfoBuilder.StripEpisodeCodePrefix(ep.Name);
                var dbHasPrefixedTitle = !string.IsNullOrWhiteSpace(strippedName) &&
                    !string.Equals(strippedName, ep.Name?.Trim(), StringComparison.Ordinal);

                var effectiveTitle = dbHasPrefixedTitle ? strippedName : ep.Name;
                var badTitle = AnimeNfoBuilder.IsGenericOrBrokenEpisodeTitle(effectiveTitle, showTitle) ||
                               AnimeNfoBuilder.IsSceneFilenameTitle(effectiveTitle);
                var missingPlot = !AnimeNfoBuilder.IsValidPlot(ep.Overview);

                // Skip healthy episodes and avoid rclone NFO I/O for missingPlot-only episodes.
                var hasStructuralDefect = (missingNumbers && hasParsed) ||
                                          canRepairLink ||
                                          falselyLocked ||
                                          badTitle ||
                                          dbHasPoisonedImdb ||
                                          dbHasPrefixedTitle;
                if (!hasStructuralDefect && !missingPlot)
                {
                    continue;
                }

                if (!hasStructuralDefect)
                {
                    if (providerManager != null && directoryService != null && normalRefresh.Count < MaxRefreshesPerRun)
                    {
                        normalRefresh.Add((ep, false));
                    }

                    continue;
                }

                if (!File.Exists(ep.Path))
                {
                    continue;
                }

                var nfoRemovedImdb = false;
                var nfoStrippedPrefix = false;
                var nfoModified = false;
                try
                {
                    var nfoPath = Path.ChangeExtension(ep.Path, ".nfo");
                    if (File.Exists(nfoPath))
                    {
                        CleanEpisodeNfo(
                            nfoPath,
                            hasParsed ? parsedSeason : null,
                            hasParsed ? parsedEpisode : null,
                            missingNumbers,
                            seriesImdbId,
                            out nfoRemovedImdb,
                            out nfoStrippedPrefix,
                            out nfoModified,
                            showTitle);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
                {
                    logger.LogDebug(ex, "Could not repair sidecar NFO for {Path}", ep.Path);
                }

                var hadPoisonedSeriesImdb = dbHasPoisonedImdb || nfoRemovedImdb;
                var needsDbEdit = falselyLocked ||
                                  (missingNumbers && hasParsed) ||
                                  canRepairLink ||
                                  dbHasPoisonedImdb ||
                                  dbHasPrefixedTitle ||
                                  nfoModified;
                var needsRefresh = (missingNumbers && hasParsed) ||
                                   canRepairLink ||
                                   badTitle ||
                                   missingPlot ||
                                   hadPoisonedSeriesImdb ||
                                   nfoStrippedPrefix ||
                                   dbHasPrefixedTitle;

                if (!needsDbEdit && !needsRefresh)
                {
                    continue;
                }

                if (needsDbEdit)
                {
                    ep.IsLocked = false;
                    ApplyParentLinkageRepair(ep, parentSeries, parentSeason);
                    if (missingNumbers && hasParsed)
                    {
                        ep.ParentIndexNumber = parsedSeason;
                        ep.IndexNumber = parsedEpisode;
                    }

                    if (dbHasPrefixedTitle && !string.IsNullOrWhiteSpace(strippedName))
                    {
                        ep.Name = strippedName;
                        ep.SortName = null;
                    }

                    if (dbHasPoisonedImdb && ep.ProviderIds != null)
                    {
                        ep.ProviderIds.Remove(nameof(MetadataProvider.Imdb));
                    }

                    var updateParent = (BaseItem?)parentSeason ?? (BaseItem?)parentSeries ?? ep.GetParent();
                    await libraryManager.UpdateItemAsync(ep, updateParent, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                    repaired++;
                }

                if (needsRefresh && providerManager != null && directoryService != null)
                {
                    if ((missingNumbers && hasParsed) || badTitle || canRepairLink)
                    {
                        urgentRefresh.Add((ep, true));
                    }
                    else if (hadPoisonedSeriesImdb || dbHasPrefixedTitle || nfoStrippedPrefix)
                    {
                        highPriorityRefresh.Add((ep, hadPoisonedSeriesImdb));
                    }
                    else
                    {
                        normalRefresh.Add((ep, false));
                    }
                }
            }

            var refreshQueue = urgentRefresh
                .Concat(highPriorityRefresh)
                .Concat(normalRefresh)
                .Take(MaxRefreshesPerRun)
                .ToList();

            if (refreshQueue.Count > 0 && providerManager != null && directoryService != null)
            {
                var refreshed = 0;
                await BoundedParallel.ForEachAsync(refreshQueue, MaxRefreshConcurrency, async (entry, ct) =>
                {
                    try
                    {
                        await providerManager.RefreshSingleItem(
                            entry.Episode,
                            new MetadataRefreshOptions(directoryService)
                            {
                                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                                ImageRefreshMode = MetadataRefreshMode.Default,
                                ReplaceAllMetadata = entry.ReplaceAllMetadata,
                                ReplaceAllImages = false
                            },
                            ct).ConfigureAwait(false);
                        Interlocked.Increment(ref refreshed);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogDebug(ex, "EpisodeNumberRepairHelper refresh failed for {Path}", entry.Episode.Path);
                    }
                }, cancellationToken).ConfigureAwait(false);

                logger.LogInformation("EpisodeNumberRepairHelper refreshed metadata for {Count}/{Queued} episode(s).", refreshed, refreshQueue.Count);
            }

            if (repaired > 0)
            {
                logger.LogInformation("EpisodeNumberRepairHelper repaired {Count} episode(s).", repaired);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "EpisodeNumberRepairHelper failed while scanning episodes.");
        }

        return repaired;
    }

    private static string? ResolveSeriesImdbId(Episode ep, ILibraryManager libraryManager, Dictionary<string, string?> cache, Series? parentSeries = null)
    {
        var series = parentSeries ?? (ep.SeriesId != Guid.Empty ? libraryManager.GetItemById(ep.SeriesId) as Series : null);
        var direct = series?.GetProviderId(MetadataProvider.Imdb)?.Trim();
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        var seasonDir = Path.GetDirectoryName(ep.Path);
        var seriesDir = string.IsNullOrWhiteSpace(seasonDir) ? null : Path.GetDirectoryName(seasonDir);
        if (string.IsNullOrWhiteSpace(seriesDir))
        {
            return null;
        }

        if (cache.TryGetValue(seriesDir, out var cached))
        {
            return cached;
        }

        var tvShowNfo = Path.Combine(seriesDir, "tvshow.nfo");
        string? found = null;
        if (File.Exists(tvShowNfo))
        {
            try
            {
                var doc = XDocument.Load(tvShowNfo);
                found = doc.Root?.Element("imdbid")?.Value?.Trim()
                    ?? doc.Root?.Element("imdb_id")?.Value?.Trim()
                    ?? doc.Root?.Elements("uniqueid")
                        .FirstOrDefault(e => string.Equals((string?)e.Attribute("type"), "imdb", StringComparison.OrdinalIgnoreCase))
                        ?.Value?.Trim();
            }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
            {
                found = null;
            }
        }

        cache[seriesDir] = found;
        return found;
    }
}
