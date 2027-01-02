using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Finds non-external <see cref="Series"/>, <see cref="Season"/>, and <see cref="Movie"/> items left with
/// <c>DateLastRefreshed == MinValue</c> (e.g. after a cancelled library scan, which causes Jellyfin 10.11+
/// to hide them from user API queries) and refreshes them synchronously with bounded concurrency.
/// </summary>
internal static class UnrefreshedItemRepairHelper
{
    internal const int MaxRefreshesPerRun = 150;
    private const int MaxRefreshConcurrency = 2;

    internal static async Task<int> RefreshUnrefreshedContainersAsync(
        ILibraryManager libraryManager,
        IProviderManager? providerManager,
        IDirectoryService? directoryService,
        ILogger logger,
        CancellationToken cancellationToken,
        int maxRefreshes = MaxRefreshesPerRun)
    {
        if (providerManager == null || maxRefreshes <= 0)
        {
            return 0;
        }

        var targets = new List<BaseItem>();
        var seen = new HashSet<Guid>();
        var eligibleRoots = EpisodeNumberRepairHelper.ResolveEligibleTopParentIds(libraryManager);

        IEnumerable<Guid> rootScope = eligibleRoots.Count > 0
            ? eligibleRoots
            : new[] { Guid.Empty };

        foreach (var rootId in rootScope)
        {
            if (targets.Count >= maxRefreshes)
            {
                break;
            }

            var query = new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series, BaseItemKind.Season, BaseItemKind.Movie },
                IsVirtualItem = false,
                Recursive = true
            };
            if (rootId != Guid.Empty)
            {
                query.ParentId = rootId;
            }

            var items = LibraryQueryHelper.GetItemsPaged(libraryManager, query);
            foreach (var item in items)
            {
                if (item.Id == Guid.Empty || !seen.Add(item.Id))
                {
                    continue;
                }

                if (!NeedsInitialRefresh(item))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(item.Path) && !File.Exists(item.Path) && !Directory.Exists(item.Path))
                {
                    continue;
                }

                targets.Add(item);
                if (targets.Count >= maxRefreshes)
                {
                    break;
                }
            }
        }

        if (targets.Count == 0)
        {
            return 0;
        }

        var ordered = targets
            .OrderBy(GetTypePriority)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var refreshed = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxRefreshConcurrency,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(ordered, parallelOptions, async (item, ct) =>
        {
            try
            {
                await providerManager.RefreshSingleItem(
                    item,
                    new MetadataRefreshOptions(directoryService)
                    {
                        MetadataRefreshMode = MetadataRefreshMode.Default,
                        ImageRefreshMode = MetadataRefreshMode.Default,
                        ReplaceAllMetadata = false,
                        ReplaceAllImages = false
                    },
                    ct).ConfigureAwait(false);
                Interlocked.Increment(ref refreshed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "UnrefreshedItemRepairHelper failed for {Type} {Path}", item.GetType().Name, item.Path);
            }
        }).ConfigureAwait(false);

        logger.LogInformation(
            "UnrefreshedItemRepairHelper refreshed {Refreshed}/{Total} unrefreshed container item(s).",
            refreshed,
            ordered.Count);

        return refreshed;
    }

    internal static bool NeedsInitialRefresh(BaseItem item)
    {
        if (item.IsLocked || item.IsVirtualItem)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(item.Path) && EpisodeNumberRepairHelper.IsExternalVirtualLibraryRoot(item.Path))
        {
            return false;
        }

        return item.DateLastRefreshed == DateTime.MinValue || item.DateLastRefreshed.Year < 1900;
    }

    private static int GetTypePriority(BaseItem item) => item switch
    {
        Series => 0,
        Season => 1,
        Movie => 2,
        _ => 3
    };
}
