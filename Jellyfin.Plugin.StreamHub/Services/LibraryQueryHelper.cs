using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Executes bounded, paginated <see cref="ILibraryManager.GetItemList"/> queries with
/// lightweight <see cref="DtoOptions"/> so PostgreSQL avoids unbounded 6-LEFT-JOIN temp spills.
/// </summary>
internal static class LibraryQueryHelper
{
    internal const int DefaultPageSize = 500;

    internal static List<BaseItem> GetItemsPaged(
        ILibraryManager libraryManager,
        InternalItemsQuery template,
        int pageSize = DefaultPageSize)
    {
        var effectivePageSize = Math.Max(1, pageSize);
        var results = new List<BaseItem>();
        var seenIds = new HashSet<Guid>();
        var offset = 0;

        template.EnableTotalRecordCount = false;
        template.DtoOptions ??= new DtoOptions(false);
        if (template.OrderBy is null || template.OrderBy.Count == 0)
        {
            template.OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)];
        }

        while (true)
        {
            template.StartIndex = offset;
            template.Limit = effectivePageSize;

            var page = libraryManager.GetItemList(template);
            if (page is null || page.Count == 0)
            {
                break;
            }

            var added = 0;
            foreach (var item in page)
            {
                if (item != null && (item.Id == Guid.Empty || seenIds.Add(item.Id)))
                {
                    results.Add(item);
                    added++;
                }
            }

            if (page.Count < effectivePageSize || added == 0)
            {
                break;
            }

            offset += page.Count;
        }

        return results;
    }
}
