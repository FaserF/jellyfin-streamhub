using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class UserTasteProfileService
{
    private static void TrimCache<T>(ConcurrentDictionary<Guid, (DateTime ExpiresUtc, T Data)> cache, DateTime now)
    {
        if (cache.Count <= MaxTasteCacheEntries) return;
        foreach (var kv in cache)
        {
            if (kv.Value.ExpiresUtc <= now) cache.TryRemove(kv.Key, out _);
        }

        if (cache.Count > MaxTasteCacheEntries)
        {
            foreach (var kv in cache.OrderBy(x => x.Value.ExpiresUtc).Take(cache.Count - MaxTasteCacheEntries))
            {
                cache.TryRemove(kv.Key, out _);
            }
        }
    }

    internal static bool IsLikelyAnimeItem(BaseItem item, IReadOnlyList<string> genres, IReadOnlyList<string> tags)
    {
        if (TasteProfileHelpers.IsLikelyAnime(genres, null, item.Path, null))
        {
            return true;
        }

        if (item.ProviderIds != null &&
            (item.ProviderIds.ContainsKey("AniList") ||
             item.ProviderIds.ContainsKey("AniDB") ||
             item.ProviderIds.ContainsKey("MyAnimeList") ||
             item.ProviderIds.ContainsKey("Kitsu")))
        {
            return true;
        }

        return tags.Any(t =>
            string.Equals(t, "anime", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "isekai", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "manga", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "light novel", StringComparison.OrdinalIgnoreCase));
    }

    private static DateTimeOffset? ToUtcOffset(DateTime? dt)
    {
        if (!dt.HasValue)
        {
            return null;
        }

        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => new DateTimeOffset(dt.Value, TimeSpan.Zero),
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => new DateTimeOffset(DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc))
        };
    }
}
