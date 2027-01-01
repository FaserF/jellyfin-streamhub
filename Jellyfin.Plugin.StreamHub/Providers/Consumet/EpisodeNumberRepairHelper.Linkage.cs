using System;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class EpisodeNumberRepairHelper
{
    /// <summary>
    /// Resolves the owning <see cref="Series"/> and <see cref="Season"/> for an episode whose
    /// <see cref="Episode.SeriesId"/> or <see cref="Episode.SeasonId"/> was cleared to <see cref="Guid.Empty"/>.
    /// </summary>
    internal static bool TryResolveParentSeriesAndSeason(
        Episode ep,
        ILibraryManager libraryManager,
        out Series? series,
        out Season? season)
    {
        series = null;
        season = null;

        BaseItem? parent = ep.ParentId != Guid.Empty
            ? libraryManager.GetItemById(ep.ParentId)
            : null;
        parent ??= ep.GetParent();

        if (parent is Season parentSeason)
        {
            season = parentSeason;
            series = ResolveSeriesFromSeason(parentSeason, libraryManager);
        }
        else if (parent is Series directSeries)
        {
            series = directSeries;
        }

        if (season == null && ep.SeasonId != Guid.Empty)
        {
            season = libraryManager.GetItemById(ep.SeasonId) as Season;
        }

        if (series == null && season != null)
        {
            series = ResolveSeriesFromSeason(season, libraryManager);
        }

        return series != null || season != null;
    }

    /// <summary>
    /// Restores missing <see cref="Episode.SeriesId"/>, <see cref="Episode.SeriesName"/>,
    /// <see cref="Episode.SeasonId"/>, and <see cref="Episode.SeasonName"/> values from resolved parents.
    /// </summary>
    internal static bool ApplyParentLinkageRepair(
        Episode ep,
        Series? parentSeries,
        Season? parentSeason)
    {
        var changed = false;

        if (ep.SeriesId == Guid.Empty && parentSeries != null && parentSeries.Id != Guid.Empty)
        {
            ep.SeriesId = parentSeries.Id;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(ep.SeriesName) && !string.IsNullOrWhiteSpace(parentSeries?.Name))
        {
            ep.SeriesName = parentSeries.Name;
            changed = true;
        }

        if (ep.SeasonId == Guid.Empty && parentSeason != null && parentSeason.Id != Guid.Empty)
        {
            ep.SeasonId = parentSeason.Id;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(ep.SeasonName) && !string.IsNullOrWhiteSpace(parentSeason?.Name))
        {
            ep.SeasonName = parentSeason.Name;
            changed = true;
        }

        return changed;
    }

    private static Series? ResolveSeriesFromSeason(Season season, ILibraryManager libraryManager)
    {
        if (season.SeriesId != Guid.Empty && libraryManager.GetItemById(season.SeriesId) is Series bySeriesId)
        {
            return bySeriesId;
        }

        if (season.ParentId != Guid.Empty && libraryManager.GetItemById(season.ParentId) is Series byParentId)
        {
            return byParentId;
        }

        return season.GetParent() as Series;
    }
}
