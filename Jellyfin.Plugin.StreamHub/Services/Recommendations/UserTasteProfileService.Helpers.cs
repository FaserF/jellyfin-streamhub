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

    private static readonly HashSet<string> JapaneseAnimeGenres = new(StringComparer.OrdinalIgnoreCase)
    {
        "Action", "Adventure", "Fantasy", "Sci-Fi", "Science Fiction", "Comedy",
        "Drama", "Romance", "Mystery", "Psychological", "Supernatural", "Animation", "Anime"
    };

    private static readonly HashSet<string> AnimeTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "anime", "isekai", "manga", "light novel", "shonen", "shounen", "seinen", "shojo", "shoujo"
    };

    internal static bool IsLikelyAnimeItem(BaseItem item, IReadOnlyList<string> genres, IReadOnlyList<string> tags)
    {
        var itemLang = TryInferLanguageNoDb(item);
        if (TasteProfileHelpers.IsLikelyAnime(genres, itemLang, item.Path, null))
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

        if (string.Equals(itemLang, "ja", StringComparison.OrdinalIgnoreCase) &&
            (genres.Count == 0 || genres.Any(g => JapaneseAnimeGenres.Contains(g))))
        {
            return true;
        }

        return tags.Any(t => AnimeTags.Contains(t));
    }

    private static string? TryInferLanguageNoDb(BaseItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.PreferredMetadataLanguage))
        {
            return NormalizeIsoLanguage(item.PreferredMetadataLanguage);
        }

        if (item.Tags != null)
        {
            foreach (var tag in item.Tags)
            {
                if (tag.StartsWith("lang:", StringComparison.OrdinalIgnoreCase))
                {
                    return NormalizeIsoLanguage(tag[5..]);
                }
            }
        }

        return null;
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
