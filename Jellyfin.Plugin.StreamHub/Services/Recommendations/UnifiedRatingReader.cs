using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FaserF.Jellyfin.Common.Recommendations;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// High-rated seed item extracted from explicit user ratings stores.
/// </summary>
public sealed record ExplicitRatingSeed(int? TmdbId, string MediaType, string Title, double Rating);

/// <summary>
/// Merged explicit ratings for a user across both Jellyfin.Plugin.Ratings (0-10, higher precedence)
/// and AiSearch ratings (1-5 stars scaled to 0-10).
/// </summary>
public sealed class UserExplicitRatings
{
    public static readonly UserExplicitRatings Empty = new();

    public Dictionary<string, double> ByItemId { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, double> ByTmdbKey { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, double> ByTitleKey { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> RatedExclusionKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<ExplicitRatingSeed> HighRatedSeeds { get; } = new();

    public double? ResolveRating(Guid? itemId, int? tmdbId, string? mediaType, string? title)
    {
        if (itemId.HasValue && itemId.Value != Guid.Empty && ByItemId.TryGetValue(itemId.Value.ToString("N"), out var byId))
        {
            return byId;
        }

        if (tmdbId.HasValue && tmdbId.Value > 0)
        {
            var normType = NormalizeMediaType(mediaType);
            if (ByTmdbKey.TryGetValue($"tmdb:{normType}:{tmdbId.Value}", out var byTmdb))
            {
                return byTmdb;
            }
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            var titleKey = RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(title));
            if (titleKey.Length > 0 && ByTitleKey.TryGetValue(titleKey, out var byTitle))
            {
                return byTitle;
            }
        }

        return null;
    }

    public static string NormalizeMediaType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return "tv";
        }

        var m = mediaType.Trim().ToLowerInvariant();
        return m is "movie" or "movies" or "film" ? "movie" : "tv";
    }
}

/// <summary>
/// Reads and merges explicit user ratings from both AiSearch (1-5 stars) and Jellyfin.Plugin.Ratings (0-10).
/// The 0-10 store always takes precedence on conflict. Generic season titles (e.g. "Staffel 1") are never indexed by title.
/// </summary>
public sealed class UnifiedRatingReader
{
    private static readonly Regex GenericSeasonTitleRegex = new(@"^(staffel|season)\s*\d+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly string _dataPath;
    private readonly ILogger<UnifiedRatingReader>? _logger;

    public UnifiedRatingReader(IApplicationPaths applicationPaths, ILogger<UnifiedRatingReader>? logger = null)
    {
        _dataPath = applicationPaths.DataPath;
        _logger = logger;
    }

    internal UnifiedRatingReader(string dataPath, ILogger<UnifiedRatingReader>? logger = null)
    {
        _dataPath = dataPath;
        _logger = logger;
    }

    public static bool IsGenericSeasonTitle(string? title)
        => string.IsNullOrWhiteSpace(title) || GenericSeasonTitleRegex.IsMatch(TasteProfileHelpers.CleanDisplayTitle(title));

    public UserExplicitRatings ReadForUser(Guid userId)
    {
        var result = new UserExplicitRatings();
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(_dataPath))
        {
            return result;
        }

        // 1. Lower precedence: AiSearch 1-5 star ratings ({DataPath}/aisearch/ratings/{userId:N}.json)
        ReadAiSearchRatings(userId, result);

        // 2. Higher precedence: Jellyfin.Plugin.Ratings 0-10 ({DataPath}/ratings/ratings.json)
        ReadPluginRatings(userId, result);

        return result;
    }

    private void ReadAiSearchRatings(Guid userId, UserExplicitRatings target)
    {
        var filePath = Path.Combine(_dataPath, "aisearch", "ratings", $"{userId:N}.json");
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            if (!TryGetPropertyIgnoreCase(doc.RootElement, "Ratings", out var ratingsEl) || ratingsEl.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var entry in ratingsEl.EnumerateArray())
            {
                if (!TryGetDoubleIgnoreCase(entry, "Stars", out var stars) || stars <= 0)
                {
                    continue;
                }

                var score10 = Math.Clamp(stars * 2.0, 0.0, 10.0);
                var itemIdStr = TryGetStringIgnoreCase(entry, "ItemId");
                var title = TryGetStringIgnoreCase(entry, "Title");
                var itemId = Guid.TryParse(itemIdStr, out var g) ? g : (Guid?)null;
                ApplyRating(target, itemId, tmdbId: null, mediaType: null, title, score10, overwrite: false);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to read AiSearch ratings for {UserId}", userId);
        }
    }

    private void ReadPluginRatings(Guid userId, UserExplicitRatings target)
    {
        var filePath = Path.Combine(_dataPath, "ratings", "ratings.json");
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                var entryUserStr = TryGetStringIgnoreCase(entry, "userId");
                if (!Guid.TryParse(entryUserStr, out var entryUserId) || entryUserId != userId)
                {
                    continue;
                }

                if (!TryGetDoubleIgnoreCase(entry, "rating", out var rating) || rating < 0)
                {
                    continue;
                }

                var score10 = Math.Clamp(rating, 0.0, 10.0);
                var itemIdStr = TryGetStringIgnoreCase(entry, "itemId");
                var itemId = Guid.TryParse(itemIdStr, out var g) ? g : (Guid?)null;
                var tmdbStr = TryGetStringIgnoreCase(entry, "tmdbId");
                int? tmdbId = int.TryParse(tmdbStr, out var parsedTmdb) && parsedTmdb > 0 ? parsedTmdb : null;
                if (!tmdbId.HasValue && TryGetPropertyIgnoreCase(entry, "tmdbId", out var tmdbEl) && tmdbEl.ValueKind == JsonValueKind.Number && tmdbEl.TryGetInt32(out var numTmdb) && numTmdb > 0)
                {
                    tmdbId = numTmdb;
                }

                var mediaType = TryGetStringIgnoreCase(entry, "mediaType");
                var title = TryGetStringIgnoreCase(entry, "title");
                ApplyRating(target, itemId, tmdbId, mediaType, title, score10, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to read Ratings plugin store for {UserId}", userId);
        }
    }

    private static void ApplyRating(
        UserExplicitRatings target,
        Guid? itemId,
        int? tmdbId,
        string? mediaType,
        string? title,
        double score10,
        bool overwrite)
    {
        var normType = UserExplicitRatings.NormalizeMediaType(mediaType);
        if (itemId.HasValue && itemId.Value != Guid.Empty)
        {
            var idKey = itemId.Value.ToString("N");
            if (overwrite || !target.ByItemId.ContainsKey(idKey))
            {
                target.ByItemId[idKey] = score10;
            }
        }

        if (tmdbId.HasValue && tmdbId.Value > 0)
        {
            var tmdbKey = $"tmdb:{normType}:{tmdbId.Value}";
            if (overwrite || !target.ByTmdbKey.ContainsKey(tmdbKey))
            {
                target.ByTmdbKey[tmdbKey] = score10;
            }

            target.RatedExclusionKeys.Add(tmdbKey);
        }

        var hasSpecificTitle = !string.IsNullOrWhiteSpace(title) && !IsGenericSeasonTitle(title);
        if (hasSpecificTitle)
        {
            var cleaned = TasteProfileHelpers.CleanDisplayTitle(title);
            var titleKey = RecommendationGenreHelpers.NormalizeTitleKey(cleaned);
            if (titleKey.Length >= 2)
            {
                if (overwrite || !target.ByTitleKey.ContainsKey(titleKey))
                {
                    target.ByTitleKey[titleKey] = score10;
                }

                target.RatedExclusionKeys.Add(titleKey);
            }

            var franchiseKey = RecommendationGenreHelpers.NormalizeFranchiseKey(cleaned);
            if (franchiseKey.Length >= 4)
            {
                target.RatedExclusionKeys.Add(franchiseKey);
            }
        }

        if (score10 >= TasteScorer.ExplicitRatingPositiveThreshold && (tmdbId.HasValue || hasSpecificTitle))
        {
            target.HighRatedSeeds.RemoveAll(s =>
                (tmdbId.HasValue && s.TmdbId == tmdbId && string.Equals(s.MediaType, normType, StringComparison.OrdinalIgnoreCase)) ||
                (hasSpecificTitle && string.Equals(s.Title, TasteProfileHelpers.CleanDisplayTitle(title), StringComparison.OrdinalIgnoreCase)));
            target.HighRatedSeeds.Add(new ExplicitRatingSeed(tmdbId, normType, hasSpecificTitle ? TasteProfileHelpers.CleanDisplayTitle(title) : string.Empty, score10));
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? TryGetStringIgnoreCase(JsonElement obj, string name)
        => TryGetPropertyIgnoreCase(obj, name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool TryGetDoubleIgnoreCase(JsonElement obj, string name, out double value)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out value))
            {
                return true;
            }

            if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }
}
