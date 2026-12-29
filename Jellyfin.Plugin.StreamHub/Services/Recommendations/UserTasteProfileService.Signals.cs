using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class UserTasteProfileService
{
    private static void RegisterOwnedKeys(
        UserTasteProfile profile,
        string cleanName,
        string mediaType,
        int? tmdbId)
    {
        var titleKey = RecommendationGenreHelpers.NormalizeTitleKey(cleanName);
        if (titleKey.Length >= 2)
        {
            profile.OwnedTitleKeys.Add(titleKey);
        }

        var franchiseKey = RecommendationGenreHelpers.NormalizeFranchiseKey(cleanName);
        if (franchiseKey.Length >= 4)
        {
            profile.OwnedFranchiseKeys.Add(franchiseKey);
        }

        if (tmdbId.HasValue && tmdbId.Value > 0)
        {
            var normType = UserExplicitRatings.NormalizeMediaType(mediaType);
            profile.OwnedTmdbKeys.Add($"tmdb:{normType}:{tmdbId.Value}");
        }
    }

    private static string? TryInferItemLanguage(BaseItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.PreferredMetadataLanguage))
        {
            return item.PreferredMetadataLanguage.Trim().ToLowerInvariant();
        }

        try
        {
            var streams = item.GetMediaStreams();
            var audio = streams?.FirstOrDefault(s =>
                s.Type == MediaBrowser.Model.Entities.MediaStreamType.Audio &&
                !string.IsNullOrWhiteSpace(s.Language));
            if (!string.IsNullOrWhiteSpace(audio?.Language))
            {
                return NormalizeIsoLanguage(audio.Language);
            }
        }
        catch
        {
            // Media streams may be unavailable for stubs/tests.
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

    internal static string NormalizeIsoLanguage(string raw)
    {
        var code = raw.Trim().ToLowerInvariant();
        return code switch
        {
            "ger" or "deu" or "german" or "deutsch" => "de",
            "eng" or "english" or "englisch" => "en",
            "jpn" or "japanese" or "japanisch" => "ja",
            "fra" or "fre" or "french" => "fr",
            "spa" or "spanish" => "es",
            "ita" or "italian" => "it",
            "kor" or "korean" => "ko",
            "zho" or "chi" or "chinese" => "zh",
            "hin" or "hindi" => "hi",
            "guj" or "gujarati" => "gu",
            _ => code.Length >= 2 ? code[..2] : code
        };
    }

    private static void RecordLanguageSignal(Dictionary<string, double> counts, ref int taggedCount, string? lang, double weight)
    {
        if (string.IsNullOrWhiteSpace(lang) || weight <= 0)
        {
            return;
        }

        var norm = NormalizeIsoLanguage(lang);
        if (norm.Length == 2)
        {
            counts[norm] = counts.GetValueOrDefault(norm) + weight;
            taggedCount++;
        }
    }

    private static void ApplyLanguageAffinity(UserTasteProfile profile, Dictionary<string, double> langCounts, int taggedCount)
    {
        profile.LanguageTaggedWatchCount = taggedCount;
        var total = langCounts.Values.Sum();
        if (total <= 0)
        {
            return;
        }

        profile.PreferredLanguages = langCounts
            .OrderByDescending(kv => kv.Value)
            .ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value / total, 4), StringComparer.OrdinalIgnoreCase);
    }

    private static void ApplyExplicitRatings(
        UserTasteProfile profile,
        UserExplicitRatings explicitRatings,
        List<EngagedEntry> hits)
    {
        foreach (var key in explicitRatings.RatedExclusionKeys)
        {
            profile.RatedExclusionKeys.Add(key);
        }

        foreach (var (k, v) in explicitRatings.ByTitleKey)
        {
            profile.ExplicitRatingsByKey[k] = v;
        }

        foreach (var (k, v) in explicitRatings.ByTmdbKey)
        {
            profile.ExplicitRatingsByKey[k] = v;
        }

        // Inject high-rated explicit seeds so strongly loved titles guide Seerr /recommendations even if play count is low.
        foreach (var seed in explicitRatings.HighRatedSeeds.OrderByDescending(s => s.Rating).Take(10))
        {
            if (seed.TmdbId.HasValue && seed.TmdbId.Value > 0)
            {
                if (!profile.SeedTmdbItems.Any(s => s.TmdbId == seed.TmdbId.Value && string.Equals(s.MediaType, seed.MediaType, StringComparison.OrdinalIgnoreCase)))
                {
                    profile.SeedTmdbItems.Insert(0, (seed.TmdbId.Value, seed.MediaType, seed.Title));
                }
            }
            else if (!string.IsNullOrWhiteSpace(seed.Title))
            {
                var matched = hits.FirstOrDefault(h => string.Equals(h.RawTitle, seed.Title, StringComparison.OrdinalIgnoreCase) && h.TmdbId.HasValue);
                if (matched?.TmdbId is int matchedId && !profile.SeedTmdbItems.Any(s => s.TmdbId == matchedId && string.Equals(s.MediaType, matched.MediaType, StringComparison.OrdinalIgnoreCase)))
                {
                    profile.SeedTmdbItems.Insert(0, (matchedId, matched.MediaType, matched.RawTitle));
                }
            }
        }

        if (profile.SeedTmdbItems.Count > 20)
        {
            profile.SeedTmdbItems = profile.SeedTmdbItems.Take(20).ToList();
        }
    }

    private void RecordFavoritePeople(Dictionary<string, double> peopleWeights, BaseItem item, double weight)
    {
        if (weight <= 0)
        {
            return;
        }

        try
        {
            var people = _libraryManager.GetPeople(item);
            if (people == null)
            {
                return;
            }

            foreach (var person in people.Take(6))
            {
                if (!string.IsNullOrWhiteSpace(person.Name))
                {
                    peopleWeights[person.Name.Trim()] = peopleWeights.GetValueOrDefault(person.Name.Trim()) + weight;
                }
            }
        }
        catch
        {
            // GetPeople may not be stubbed in unit tests.
        }
    }

    /// <summary>
    /// Returns true if the given title, franchise, or TMDb ID is already owned or explicitly rated by the user.
    /// </summary>
    public static bool IsOwnedOrRated(UserTasteProfile profile, string? title, int? tmdbId, string? mediaType)
    {
        if (tmdbId.HasValue && tmdbId.Value > 0)
        {
            var tmdbKey = $"tmdb:{UserExplicitRatings.NormalizeMediaType(mediaType)}:{tmdbId.Value}";
            if (profile.OwnedTmdbKeys.Contains(tmdbKey) || profile.RatedExclusionKeys.Contains(tmdbKey))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            var cleaned = TasteProfileHelpers.CleanDisplayTitle(title);
            var titleKey = RecommendationGenreHelpers.NormalizeTitleKey(cleaned);
            if (titleKey.Length >= 2 && (profile.OwnedTitleKeys.Contains(titleKey) || profile.RatedExclusionKeys.Contains(titleKey)))
            {
                return true;
            }

            var franchiseKey = RecommendationGenreHelpers.NormalizeFranchiseKey(cleaned);
            if (franchiseKey.Length >= 4 && (profile.OwnedFranchiseKeys.Contains(franchiseKey) || profile.RatedExclusionKeys.Contains(franchiseKey)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lightweight lookup of currently watched/completed/in-progress title keys and item IDs for warm-cache live stripping.
    /// </summary>
    public (HashSet<Guid> ItemIds, HashSet<string> TitleKeys) GetRecentlyWatchedKeys(Guid userId, PluginConfiguration config)
    {
        var itemIds = new HashSet<Guid>();
        var titleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var user = _userManager.GetUserById(userId);
        if (user == null)
        {
            return (itemIds, titleKeys);
        }

        try
        {
            var query = new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { Jellyfin.Data.Enums.BaseItemKind.Movie, Jellyfin.Data.Enums.BaseItemKind.Series },
                Recursive = true,
                IsPlayed = true
            };
            foreach (var item in _libraryManager.GetItemList(query))
            {
                itemIds.Add(item.Id);
                var cleaned = TasteProfileHelpers.CleanDisplayTitle(item.Name);
                var key = RecommendationGenreHelpers.NormalizeTitleKey(cleaned);
                if (key.Length >= 2)
                {
                    titleKeys.Add(key);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Lightweight watched-key lookup failed for {UserId}", userId);
        }

        return (itemIds, titleKeys);
    }
}
