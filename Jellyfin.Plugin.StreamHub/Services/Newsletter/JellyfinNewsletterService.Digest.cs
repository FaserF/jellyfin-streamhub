using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

public sealed partial class JellyfinNewsletterService
{
    /// <summary>
    /// Builds the structured 3-section weekly personalized digest for a user, reusing warm
    /// <see cref="Services.Recommendations.RecommendationCacheStore"/> entries with 0 extra AI tokens.
    /// </summary>
    public async Task<WeeklyDigestResponse> BuildWeeklyDigestForUserAsync(
        Guid userId,
        PluginConfiguration config,
        string? language = null,
        bool useCache = true,
        CancellationToken cancellationToken = default)
    {
        _cacheStore?.RecordFeatureAccess(userId, "newsletter");
        var effectiveLang = !string.IsNullOrWhiteSpace(language) ? language : config.NewsletterLanguage;
        var pref = await _preferencesStore.GetOrDefaultAsync(userId, null, cancellationToken).ConfigureAwait(false);
        var user = _userManager?.GetUserById(userId);
        var nowUtc = DateTime.UtcNow;
        var cutoffUtc = nowUtc.AddDays(-Math.Max(1, config.NewsletterObservedDays));
        var jfUrl = ResolveJellyfinUrl(config);
        var isDe = string.Equals(effectiveLang, "de", StringComparison.OrdinalIgnoreCase);

        // Fast path: serve warm cached evening feed immediately without scanning episodes.
        var cached = useCache ? _cacheStore?.GetUserEntry(userId) : null;
        if (cached?.CachedEveningFeed != null)
        {
            var cFeed = cached.CachedEveningFeed;
            var fastCatchUp = _tasteService?.BuildCatchUpNewEpisodes(userId, config) ?? cFeed.CatchUpNewEpisodes;
            return new WeeklyDigestResponse
            {
                UserId = userId,
                Username = !string.IsNullOrWhiteSpace(cached.Username) ? cached.Username : (user?.Username ?? string.Empty),
                Language = effectiveLang,
                PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, config.NewsletterObservedDays)),
                PeriodEndUtc = DateTimeOffset.UtcNow,
                GeneratedAtUtc = cFeed.GeneratedAtUtc,
                CacheHit = true,
                ActivityTier = cached.ActivityTier,
                NewEpisodesForYou = (fastCatchUp.Count > 0 ? fastCatchUp : cFeed.CatchUpNewEpisodes).Take(12).ToList(),
                NewInJellyfinForYou = cFeed.LocalLibraryPicks.Take(12).ToList(),
                WeekendGemsAndSeerr = cFeed.SeerrDiscoveryPicks.Take(12).ToList(),
                TasteSummary = cFeed.TasteSummary
            };
        }

        var watchState = BuildUserWatchStateSets(user, cutoffUtc, nowUtc, jfUrl);
        var (_, _, catchUp) = FilterByWatchState(Array.Empty<NewsletterEntry>(), Array.Empty<NewsletterEntry>(), watchState, pref.IncludeWatchedOrInProgress, isDe);

        WeeklyDigestResponse digest;
        if (_recommendationService != null)
        {
            digest = await _recommendationService.BuildWeeklyDigestAsync(userId, config, effectiveLang, useCache, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (cached?.CachedWeeklyDigest != null)
            {
                digest = cached.CachedWeeklyDigest;
                digest.CacheHit = true;
                digest.Language = effectiveLang;
            }
            else
            {
                var profile = _tasteService?.BuildProfile(userId, null, config);
                digest = new WeeklyDigestResponse
                {
                    UserId = userId,
                    Username = profile?.Username ?? user?.Username ?? string.Empty,
                    Language = effectiveLang,
                    PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, config.NewsletterObservedDays)),
                    PeriodEndUtc = DateTimeOffset.UtcNow,
                    GeneratedAtUtc = DateTimeOffset.UtcNow,
                    CacheHit = false,
                    ActivityTier = cached?.ActivityTier ?? "Active",
                    NewEpisodesForYou = profile?.CatchUpNewEpisodes.Take(10).ToList() ?? new List<CatchUpEpisodeItem>(),
                    NewInJellyfinForYou = new List<RecommendationItem>(),
                    WeekendGemsAndSeerr = new List<RecommendationItem>()
                };
                _cacheStore?.SaveWeeklyDigest(userId, digest.Username, digest);
            }
        }

        return MergeDigestCatchUpAndFilter(digest, catchUp, watchState, pref.IncludeWatchedOrInProgress, user, effectiveLang, cutoffUtc, nowUtc) ?? digest;
    }

    private async Task<WeeklyDigestResponse?> TryGetWarmDigestAsync(
        Guid userId,
        PluginConfiguration config,
        string? language,
        bool includeWatchedOrInProgress,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || (_cacheStore == null && _tasteService == null))
        {
            return null;
        }

        _cacheStore?.RecordFeatureAccess(userId, "newsletter");
        var entry = _cacheStore?.GetUserEntry(userId);
        if (entry?.CachedEveningFeed != null)
        {
            var catchUp = _tasteService?.BuildCatchUpNewEpisodes(userId, config) ?? entry.CachedEveningFeed.CatchUpNewEpisodes;
            return new WeeklyDigestResponse
            {
                UserId = userId,
                Username = entry.Username,
                Language = string.IsNullOrWhiteSpace(language) ? config.NewsletterLanguage : language,
                PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, config.NewsletterObservedDays)),
                PeriodEndUtc = DateTimeOffset.UtcNow,
                GeneratedAtUtc = entry.GeneratedAtUtc ?? DateTimeOffset.UtcNow,
                CacheHit = true,
                ActivityTier = entry.ActivityTier,
                NewEpisodesForYou = catchUp.Take(8).ToList(),
                NewInJellyfinForYou = entry.CachedEveningFeed.LocalLibraryPicks.Take(8).ToList(),
                WeekendGemsAndSeerr = entry.CachedEveningFeed.SeerrDiscoveryPicks.Take(8).ToList(),
                TasteSummary = entry.CachedEveningFeed.TasteSummary
            };
        }

        if (_recommendationService != null && config.NewsletterEnableAiPersonalization)
        {
            try
            {
                return await _recommendationService.BuildWeeklyDigestAsync(userId, config, language, useCache: true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Newsletter could not build cached digest for user {UserId}", userId);
            }
        }

        return null;
    }

    private static WeeklyDigestResponse? MergeDigestCatchUpAndFilter(
        WeeklyDigestResponse? digest,
        List<CatchUpEpisodeItem> freshCatchUp,
        UserWatchStateSets? watchState,
        bool includeWatchedOrInProgress,
        User? user,
        string? language,
        DateTime cutoffUtc,
        DateTime nowUtc)
    {
        if (digest == null && freshCatchUp.Count == 0)
        {
            return null;
        }

        var result = digest ?? new WeeklyDigestResponse
        {
            UserId = user?.Id ?? Guid.Empty,
            Username = user?.Username ?? string.Empty,
            Language = string.IsNullOrWhiteSpace(language) ? "en" : language,
            PeriodStartUtc = new DateTimeOffset(cutoffUtc, TimeSpan.Zero),
            PeriodEndUtc = new DateTimeOffset(nowUtc, TimeSpan.Zero),
            GeneratedAtUtc = DateTimeOffset.UtcNow
        };

        if (freshCatchUp.Count > 0)
        {
            var merged = new List<CatchUpEpisodeItem>(freshCatchUp);
            var seen = new HashSet<string>(
                freshCatchUp.Select(c => FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeTitleKey(c.SeriesTitle)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var existing in result.NewEpisodesForYou)
            {
                var key = FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeTitleKey(existing.SeriesTitle);
                if (seen.Add(key))
                {
                    merged.Add(existing);
                }
            }

            result.NewEpisodesForYou = merged.Take(10).ToList();
        }

        if (!includeWatchedOrInProgress && watchState != null)
        {
            result.NewInJellyfinForYou = result.NewInJellyfinForYou
                .Where(i => !IsWatchedOrStarted(i.Title, i.TmdbId, watchState))
                .ToList();
            result.WeekendGemsAndSeerr = result.WeekendGemsAndSeerr
                .Where(i => !IsWatchedOrStarted(i.Title, i.TmdbId, watchState))
                .ToList();
        }

        return result;
    }

    private double? TryGetAnimeAffinityRatio(Guid userId, PluginConfiguration config)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        var cachedRatio = _cacheStore?.GetUserEntry(userId)?.CachedEveningFeed?.TasteSummary?.AnimeAffinityRatio;
        if (cachedRatio.HasValue)
        {
            return cachedRatio.Value;
        }

        if (_tasteService == null)
        {
            return null;
        }

        try
        {
            return _tasteService.BuildProfile(userId, null, config).AnimeAffinityRatio;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not resolve anime affinity ratio for user {UserId}", userId);
            return null;
        }
    }
}
