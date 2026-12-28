using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.StreamHub.Services;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

/// <summary>
/// Built-in Jellyfin newsletter service with true episode aggregation, per-user preferences,
/// AI personalization, signed unsubscribe links, and full DE/EN localization.
/// </summary>
public sealed partial class JellyfinNewsletterService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<JellyfinNewsletterService> _logger;
    private readonly NewsletterAiPersonalizer _aiPersonalizer;
    private readonly IUserManager? _userManager;
    private readonly NewsletterUserPreferencesStore _preferencesStore;
    private readonly UserTasteProfileService? _tasteService;
    private readonly RecommendationCacheStore? _cacheStore;
    private readonly AiRecommendationService? _recommendationService;

    public JellyfinNewsletterService(
        ILibraryManager libraryManager,
        IHttpClientFactory httpClientFactory,
        ILogger<JellyfinNewsletterService> logger,
        IUserManager? userManager = null,
        IUserDataManager? userDataManager = null,
        UserTasteProfileService? tasteService = null,
        OmniRouteChatClient? chatClient = null,
        NewsletterUserPreferencesStore? preferencesStore = null,
        RecommendationCacheStore? cacheStore = null,
        AiRecommendationService? recommendationService = null)
    {
        _libraryManager = libraryManager;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _tasteService = tasteService;
        _cacheStore = cacheStore;
        _recommendationService = recommendationService;
        _preferencesStore = preferencesStore ?? new NewsletterUserPreferencesStore();
        _aiPersonalizer = new NewsletterAiPersonalizer(
            libraryManager,
            userManager,
            userDataManager,
            tasteService,
            chatClient,
            httpClientFactory,
            logger);
    }

    public async Task<(string Subject, string Html, int MovieCount, int SeriesCount, DateTime PeriodStartUtc, DateTime PeriodEndUtc)> PreviewNewsletterAsync(
        PluginConfiguration config,
        int? observedDaysOverride = null,
        DateTime? sinceUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tmdbCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var (cutoffUtc, nowUtc, allMovies, allSeries, jfUrl) = CollectMedia(config, observedDaysOverride, sinceUtcOverride, includeAnimeForPerUser: true);
        var movies = config.NewsletterExcludeAnime ? allMovies.Where(m => !m.IsAnime).ToList() : allMovies;
        var series = config.NewsletterExcludeAnime ? allSeries.Where(s => !s.IsAnime).ToList() : allSeries;

        List<NewsletterRecommendation>? recs = null;
        WeeklyDigestResponse? digest = null;
        string? previewUsername = null;
        string? unsubUrl = null;
        var selfServiceUrl = BuildSelfServiceUrl(jfUrl);

        var previewUser = _userManager?.GetUsers().FirstOrDefault();
        if (previewUser != null)
        {
            unsubUrl = BuildUnsubscribeUrl(jfUrl, previewUser.Id, config);
            var previewPref = await _preferencesStore.GetOrDefaultAsync(previewUser.Id, previewUser.Username, cancellationToken).ConfigureAwait(false);
            digest = await TryGetWarmDigestAsync(previewUser.Id, config, config.NewsletterLanguage, previewPref.IncludeWatchedOrInProgress, cancellationToken).ConfigureAwait(false);
            var previewIncludeAnime = ResolveEffectiveIncludeAnime(previewUser.Username, null, previewPref, config, digest?.TasteSummary?.AnimeAffinityRatio);
            if (previewIncludeAnime && config.NewsletterExcludeAnime)
            {
                movies = allMovies;
                series = allSeries;
            }

            var previewWatch = BuildUserWatchStateSets(previewUser, cutoffUtc, nowUtc, jfUrl);
            var isDePreview = string.Equals(config.NewsletterLanguage, "de", StringComparison.OrdinalIgnoreCase);
            (movies, series, var previewCatchUp) = FilterByWatchState(movies, series, previewWatch, previewPref.IncludeWatchedOrInProgress, isDePreview);
            digest = MergeDigestCatchUpAndFilter(digest, previewCatchUp, previewWatch, previewPref.IncludeWatchedOrInProgress, previewUser, config.NewsletterLanguage, cutoffUtc, nowUtc);

            if (config.NewsletterEnableAiPersonalization && (movies.Count > 0 || series.Count > 0))
            {
                if (digest == null || !digest.CacheHit)
                {
                    (movies, series, recs) = await _aiPersonalizer.PersonalizeAsync(
                        previewUser,
                        movies,
                        series,
                        config,
                        jfUrl,
                        (item, isMovie, ct) => ResolvePosterUrlAsync(item, isMovie, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, ct),
                        cancellationToken).ConfigureAwait(false);
                }

                previewUsername = previewUser.Username;
            }
        }

        var (finalMovies, finalSeries) = await EnrichDisplayedPostersAsync(movies, series, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
        await EnrichDigestPostersAsync(digest, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
        var html = NewsletterHtmlBuilder.BuildHtml(
            finalMovies,
            finalSeries,
            cutoffUtc,
            nowUtc,
            jfUrl,
            config.NewsletterMaxDisplayedItems,
            config,
            recs,
            previewUsername,
            config.NewsletterLanguage,
            selfServiceUrl,
            unsubUrl,
            digest);
        var subject = BuildSubjectForItems(config, finalMovies, finalSeries, cutoffUtc, nowUtc, config.NewsletterLanguage);
        return (subject, html, finalMovies.Count, finalSeries.Count, cutoffUtc, nowUtc);
    }

    public async Task<(string Subject, string Html, int MovieCount, int SeriesCount, DateTime PeriodStartUtc, DateTime PeriodEndUtc)> PreviewForUserAsync(
        PluginConfiguration config,
        Guid userId,
        NewsletterUserPreference effectiveOverride,
        int? daysOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = _userManager?.GetUserById(userId);
        var username = user?.Username ?? effectiveOverride.Username;
        var days = daysOverride is > 0
            ? daysOverride.Value
            : ResolveObservedDaysForFrequency(effectiveOverride.Frequency, config.NewsletterObservedDays);

        var tmdbCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var (cutoffUtc, nowUtc, allMovies, allSeries, jfUrl) = CollectMedia(config, days, null, includeAnimeForPerUser: true);
        var effectiveEmail = effectiveOverride.EmailOverride;
        var lang = !string.IsNullOrWhiteSpace(effectiveOverride.Language) ? effectiveOverride.Language : config.NewsletterLanguage;
        var digest = await TryGetWarmDigestAsync(userId, config, lang, effectiveOverride.IncludeWatchedOrInProgress, cancellationToken).ConfigureAwait(false);
        var animeRatio = digest?.TasteSummary?.AnimeAffinityRatio ?? TryGetAnimeAffinityRatio(userId, config);
        var includeAnime = ResolveEffectiveIncludeAnime(username, effectiveEmail, effectiveOverride, config, animeRatio);
        var (movies, series) = FilterForUser(allMovies, allSeries, includeAnime, effectiveOverride.ContentScope);
        var userWatch = BuildUserWatchStateSets(user, cutoffUtc, nowUtc, jfUrl);
        var isDeUser = string.Equals(lang, "de", StringComparison.OrdinalIgnoreCase);
        (movies, series, var userCatchUp) = FilterByWatchState(movies, series, userWatch, effectiveOverride.IncludeWatchedOrInProgress, isDeUser);
        digest = MergeDigestCatchUpAndFilter(digest, userCatchUp, userWatch, effectiveOverride.IncludeWatchedOrInProgress, user, lang, cutoffUtc, nowUtc);

        List<NewsletterRecommendation>? recs = null;
        if (config.NewsletterEnableAiPersonalization && user != null && (movies.Count > 0 || series.Count > 0) && digest?.CacheHit != true)
        {
            (movies, series, recs) = await _aiPersonalizer.PersonalizeAsync(
                user,
                movies,
                series,
                config,
                jfUrl,
                (item, isMovie, ct) => ResolvePosterUrlAsync(item, isMovie, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, ct),
                cancellationToken).ConfigureAwait(false);
        }

        var (finalMovies, finalSeries) = await EnrichDisplayedPostersAsync(movies, series, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
        await EnrichDigestPostersAsync(digest, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
        var selfServiceUrl = BuildSelfServiceUrl(jfUrl);
        var unsubUrl = BuildUnsubscribeUrl(jfUrl, userId, config);
        var html = NewsletterHtmlBuilder.BuildHtml(
            finalMovies,
            finalSeries,
            cutoffUtc,
            nowUtc,
            jfUrl,
            config.NewsletterMaxDisplayedItems,
            config,
            recs,
            username,
            lang,
            selfServiceUrl,
            unsubUrl,
            digest);
        var subject = BuildSubjectForItems(config, finalMovies, finalSeries, cutoffUtc, nowUtc, lang);
        return (subject, html, finalMovies.Count, finalSeries.Count, cutoffUtc, nowUtc);
    }

    public async Task<(bool Sent, int MovieCount, int SeriesCount, string Message)> SendTestForUserAsync(
        PluginConfiguration config,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var user = _userManager?.GetUserById(userId);
        if (user == null)
        {
            return (false, 0, 0, "Authenticated Jellyfin user not found.");
        }

        var pref = await _preferencesStore.GetOrDefaultAsync(userId, user.Username, cancellationToken).ConfigureAwait(false);
        var targetEmail = await ResolveUserEmailAsync(config, userId, user.Username, pref, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(targetEmail))
        {
            return (false, 0, 0, "No email address found for your account. Please enter and save your email address first.");
        }

        var (subject, html, movieCount, seriesCount, _, _) = await PreviewForUserAsync(config, userId, pref, null, cancellationToken).ConfigureAwait(false);
        if (movieCount == 0 && seriesCount == 0)
        {
            return (false, 0, 0, "No matching new movies or series found for your preferences in this period.");
        }

        var jfUrl = ResolveJellyfinUrl(config);
        var unsubUrl = BuildUnsubscribeUrl(jfUrl, userId, config);
        await SendEmailAsync(config, new[] { targetEmail }, $"[Test] {subject}", html, unsubUrl, cancellationToken).ConfigureAwait(false);
        return (true, movieCount, seriesCount, $"Test newsletter sent to {targetEmail} ({movieCount} movies, {seriesCount} series).");
    }

    public async Task<string?> ResolveUserEmailAsync(
        PluginConfiguration config,
        Guid userId,
        string? username,
        NewsletterUserPreference? pref,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(pref?.EmailOverride))
        {
            return pref.EmailOverride.Trim();
        }

        var seerrMap = await _aiPersonalizer.FetchSeerrUserMapAsync(config, cancellationToken).ConfigureAwait(false);
        foreach (var entry in seerrMap.Values)
        {
            if (Guid.TryParse(entry.JellyfinUserId, out var seerrJfId) && seerrJfId == userId)
            {
                return entry.Email;
            }

            if (!string.IsNullOrWhiteSpace(username) &&
                !string.IsNullOrWhiteSpace(entry.JellyfinUsername) &&
                string.Equals(entry.JellyfinUsername, username, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Email;
            }
        }

        return null;
    }

    public async Task<(bool Sent, int MovieCount, int SeriesCount, string Message)> SendNewsletterAsync(
        PluginConfiguration config,
        string? recipientOverride = null,
        int? observedDaysOverride = null,
        bool updateLastSent = true,
        CancellationToken cancellationToken = default,
        DateTime? sinceUtcOverride = null,
        Guid? userIdOverride = null)
    {
        var isOverride = !string.IsNullOrWhiteSpace(recipientOverride) || (userIdOverride.HasValue && userIdOverride.Value != Guid.Empty);
        _logger.LogInformation("Newsletter run started (recipientOverride={Recipient}, userIdOverride={UserId}, daysOverride={Days}, sinceOverride={Since:O}).",
            LogSanitizer.Sanitize(recipientOverride ?? "(configured)"), userIdOverride, observedDaysOverride, sinceUtcOverride);

        var tmdbCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var (cutoffUtc, nowUtc, allMovies, allSeries, jfUrl) = CollectMedia(config, observedDaysOverride, sinceUtcOverride, includeAnimeForPerUser: true);
        if (allMovies.Count == 0 && allSeries.Count == 0)
        {
            return (false, 0, 0, "No new non-excluded movies or series found in the observed period.");
        }

        var seerrMap = await _aiPersonalizer.FetchSeerrUserMapAsync(config, cancellationToken).ConfigureAwait(false);
        var recipients = isOverride ? SplitCsv(recipientOverride) : SplitCsv(config.NewsletterRecipients);
        if (!isOverride && config.NewsletterAutoFetchSeerrRecipients)
        {
            var merged = new HashSet<string>(recipients, StringComparer.OrdinalIgnoreCase);
            foreach (var email in seerrMap.Keys)
            {
                merged.Add(email);
            }

            recipients = merged.ToList();
        }

        var allPrefs = await _preferencesStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var prefsById = allPrefs.ToDictionary(p => p.UserId);
        if (userIdOverride.HasValue && userIdOverride.Value != Guid.Empty && string.IsNullOrWhiteSpace(recipientOverride))
        {
            var targetUser = _userManager?.GetUserById(userIdOverride.Value);
            prefsById.TryGetValue(userIdOverride.Value, out var targetPref);
            var resolvedTargetEmail = await ResolveUserEmailAsync(config, userIdOverride.Value, targetUser?.Username, targetPref, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(resolvedTargetEmail))
            {
                recipients = new List<string> { resolvedTargetEmail };
            }
        }
        else if (!isOverride)
        {
            var existingSet = new HashSet<string>(recipients, StringComparer.OrdinalIgnoreCase);
            foreach (var pref in allPrefs.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.EmailOverride)))
            {
                if (existingSet.Add(pref.EmailOverride!))
                {
                    recipients.Add(pref.EmailOverride!);
                }
            }
        }

        if (recipients.Count == 0)
        {
            return (false, allMovies.Count, allSeries.Count, "No newsletter recipients configured.");
        }

        var selfServiceUrl = BuildSelfServiceUrl(jfUrl);
        var sentRecipients = new List<string>();
        var deliveredAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skippedExcluded = 0, skippedDisabled = 0, skippedFrequency = 0, skippedEmpty = 0;

        foreach (var rawRecipient in recipients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var jfUser = userIdOverride.HasValue && userIdOverride.Value != Guid.Empty
                ? _userManager?.GetUserById(userIdOverride.Value) ?? _aiPersonalizer.ResolveJellyfinUser(rawRecipient, seerrMap)
                : _aiPersonalizer.ResolveJellyfinUser(rawRecipient, seerrMap);
            NewsletterUserPreference? pref = null;
            if (jfUser != null)
            {
                prefsById.TryGetValue(jfUser.Id, out pref);
            }
            else
            {
                pref = allPrefs.FirstOrDefault(p => string.Equals(p.EmailOverride, rawRecipient, StringComparison.OrdinalIgnoreCase));
                if (pref != null)
                {
                    jfUser = _userManager?.GetUserById(pref.UserId);
                }
            }

            var effectiveEmail = !string.IsNullOrWhiteSpace(pref?.EmailOverride) ? pref.EmailOverride.Trim() : rawRecipient.Trim();
            if (!deliveredAddresses.Add(effectiveEmail))
            {
                continue;
            }

            if (!isOverride)
            {
                if (IsUserInList(config.NewsletterExcludedUsers, jfUser?.Username, rawRecipient, effectiveEmail))
                {
                    skippedExcluded++;
                    continue;
                }

                if (pref is { Enabled: false })
                {
                    skippedDisabled++;
                    continue;
                }

                if (updateLastSent && IsWithinFrequencyCooldown(pref?.Frequency, pref?.LastSentUtc, nowUtc))
                {
                    skippedFrequency++;
                    continue;
                }
            }

            var lang = !string.IsNullOrWhiteSpace(pref?.Language) ? pref.Language : config.NewsletterLanguage;
            var includeWatched = pref?.IncludeWatchedOrInProgress ?? false;
            var digest = jfUser != null
                ? await TryGetWarmDigestAsync(jfUser.Id, config, lang, includeWatched, cancellationToken).ConfigureAwait(false)
                : null;
            var animeRatio = digest?.TasteSummary?.AnimeAffinityRatio ?? (jfUser != null ? TryGetAnimeAffinityRatio(jfUser.Id, config) : null);
            var includeAnime = ResolveEffectiveIncludeAnime(jfUser?.Username, effectiveEmail, pref, config, animeRatio);
            var (userMovies, userSeries) = FilterForUser(allMovies, allSeries, includeAnime, pref?.ContentScope);
            var userWatch = BuildUserWatchStateSets(jfUser, cutoffUtc, nowUtc, jfUrl);
            var isDeRecipient = string.Equals(lang, "de", StringComparison.OrdinalIgnoreCase);
            (userMovies, userSeries, var recipientCatchUp) = FilterByWatchState(userMovies, userSeries, userWatch, includeWatched, isDeRecipient);
            digest = MergeDigestCatchUpAndFilter(digest, recipientCatchUp, userWatch, includeWatched, jfUser, lang, cutoffUtc, nowUtc);
            if (userMovies.Count == 0 && userSeries.Count == 0 && (digest == null || (digest.NewEpisodesForYou.Count == 0 && digest.NewInJellyfinForYou.Count == 0 && digest.WeekendGemsAndSeerr.Count == 0)))
            {
                skippedEmpty++;
                continue;
            }

            List<NewsletterRecommendation>? recs = null;
            if (config.NewsletterEnableAiPersonalization && jfUser != null && digest?.CacheHit != true)
            {
                (userMovies, userSeries, recs) = await _aiPersonalizer.PersonalizeAsync(
                    jfUser,
                    userMovies,
                    userSeries,
                    config,
                    jfUrl,
                    (item, isMovie, ct) => ResolvePosterUrlAsync(item, isMovie, jfUrl, config.Streaming?.TmdbApiKey, tmdbCache, ct),
                    cancellationToken).ConfigureAwait(false);
            }

            var (finalMovies, finalSeries) = await EnrichDisplayedPostersAsync(userMovies, userSeries, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
            await EnrichDigestPostersAsync(digest, jfUrl, config, tmdbCache, cancellationToken).ConfigureAwait(false);
            var unsubUrl = jfUser != null ? BuildUnsubscribeUrl(jfUrl, jfUser.Id, config) : null;
            var recipientHtml = NewsletterHtmlBuilder.BuildHtml(
                finalMovies,
                finalSeries,
                cutoffUtc,
                nowUtc,
                jfUrl,
                config.NewsletterMaxDisplayedItems,
                config,
                recs,
                jfUser?.Username,
                lang,
                selfServiceUrl,
                unsubUrl,
                digest);
            var subject = BuildSubjectForItems(config, finalMovies, finalSeries, cutoffUtc, nowUtc, lang);

            await SendEmailAsync(config, new[] { effectiveEmail }, subject, recipientHtml, unsubUrl, cancellationToken).ConfigureAwait(false);
            sentRecipients.Add(effectiveEmail);

            if (updateLastSent && !isOverride && jfUser != null)
            {
                await _preferencesStore.MarkSentAsync(jfUser.Id, jfUser.Username, nowUtc, cancellationToken).ConfigureAwait(false);
            }
        }

        if (sentRecipients.Count > 0 && updateLastSent && !isOverride && Plugin.Instance != null)
        {
            Plugin.Instance.Configuration.NewsletterLastSentUtc = nowUtc;
            Plugin.Instance.SaveConfiguration();
        }

        var summary = $"Newsletter sent to {sentRecipients.Count} recipient(s) ({allMovies.Count} movies, {allSeries.Count} series; skipped: {skippedExcluded} excluded, {skippedDisabled} unsubscribed, {skippedFrequency} frequency, {skippedEmpty} empty).";
        _logger.LogInformation("{Summary}", summary);
        return (sentRecipients.Count > 0, allMovies.Count, allSeries.Count, summary);
    }

    private static string? ResolveJellyfinUrl(PluginConfiguration config) =>
        !string.IsNullOrWhiteSpace(config.NewsletterJellyfinUrl)
            ? config.NewsletterJellyfinUrl.TrimEnd('/')
            : config.PublicServerUrl?.TrimEnd('/');

    private static string? BuildSelfServiceUrl(string? jfUrl) =>
        string.IsNullOrWhiteSpace(jfUrl) ? null : $"{jfUrl.TrimEnd('/')}/StreamHub/Newsletter/SelfService";

    private string? BuildUnsubscribeUrl(string? jfUrl, Guid userId, PluginConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(jfUrl) || userId == Guid.Empty) return null;
        var token = _preferencesStore.CreateUnsubscribeToken(userId, config);
        return $"{jfUrl.TrimEnd('/')}/StreamHub/Newsletter/Unsubscribe?token={Uri.EscapeDataString(token)}";
    }

    private static string BuildSubjectForItems(
        PluginConfiguration config,
        IReadOnlyList<NewsletterEntry> movies,
        IReadOnlyList<NewsletterEntry> series,
        DateTime cutoffUtc,
        DateTime nowUtc,
        string? language)
    {
        var mJf = movies.Count(m => NewsletterHtmlBuilder.IsLocalJellyfinSource(m.Source));
        var mEm = movies.Count(m => string.Equals(m.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        var sJf = series.Count(s => NewsletterHtmlBuilder.IsLocalJellyfinSource(s.Source));
        var sEm = series.Count(s => string.Equals(s.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        return NewsletterHtmlBuilder.BuildSubject(config, movies.Count, series.Count, mJf, mEm, sJf, sEm, cutoffUtc, nowUtc, language);
    }

    private static (List<NewsletterEntry> Movies, List<NewsletterEntry> Series) FilterForUser(
        List<NewsletterEntry> allMovies,
        List<NewsletterEntry> allSeries,
        bool includeAnime,
        string? contentScope)
    {
        var scope = (contentScope ?? "all").Trim().ToLowerInvariant();
        var movies = scope == "series" ? new List<NewsletterEntry>() : allMovies.Where(m => includeAnime || !m.IsAnime).ToList();
        var series = scope == "movies" ? new List<NewsletterEntry>() : allSeries.Where(s => includeAnime || !s.IsAnime).ToList();
        return (movies, series);
    }

    private static int ResolveObservedDaysForFrequency(string? frequency, int defaultDays) =>
        (frequency ?? "weekly").Trim().ToLowerInvariant() switch
        {
            "monthly" => 30,
            "biweekly" => 14,
            _ => Math.Max(1, defaultDays)
        };
}
