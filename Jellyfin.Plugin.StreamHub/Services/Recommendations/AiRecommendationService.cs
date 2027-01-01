using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Orchestrates unified AI + Trending recommendations using OmniRoute (optional),
/// episode-aware user taste analysis, dismissal exclusions, Seerr/Jikan/Consumet discovery, and auto-provisioning.
/// </summary>
public partial class AiRecommendationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly UserTasteProfileService _tasteService;
    private readonly RecommendationDismissalStore _dismissalStore;
    private readonly OmniRouteChatClient _chatClient;
    private readonly SeerrBridgeService _seerrBridge;
    private readonly StreamRequestService _requestService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AiRecommendationService> _logger;
    private readonly SeerrDiscoveryScorer _discoveryScorer;
    private readonly RecommendationCacheStore? _cacheStore;
    private readonly RecommendationPreferencesStore? _preferencesStore;
    private readonly SyncExclusionReader? _syncExclusionReader;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiRecommendationService"/> class.
    /// </summary>
    public AiRecommendationService(
        UserTasteProfileService tasteService,
        RecommendationDismissalStore dismissalStore,
        OmniRouteChatClient chatClient,
        SeerrBridgeService seerrBridge,
        StreamRequestService requestService,
        IHttpClientFactory httpClientFactory,
        ILogger<AiRecommendationService> logger,
        RecommendationCacheStore? cacheStore = null,
        RecommendationPreferencesStore? preferencesStore = null,
        SyncExclusionReader? syncExclusionReader = null)
    {
        _tasteService = tasteService;
        _dismissalStore = dismissalStore;
        _chatClient = chatClient;
        _seerrBridge = seerrBridge;
        _requestService = requestService;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _cacheStore = cacheStore;
        _preferencesStore = preferencesStore;
        _syncExclusionReader = syncExclusionReader;
        _discoveryScorer = new SeerrDiscoveryScorer(seerrBridge, httpClientFactory, logger);
    }

    /// <summary>
    /// Generates enriched, personalized recommendations (AI + optional Trending context, with retry &amp; taste-aware fallback).
    /// </summary>
    public Task<RecommendationResponse> GenerateAsync(
        RecommendationRequest request,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
        => GenerateInternalAsync(request, config, prebuiltProfile: null, cancellationToken);

    internal async Task<RecommendationResponse> GenerateInternalAsync(
        RecommendationRequest request,
        PluginConfiguration config,
        UserTasteProfile? prebuiltProfile,
        CancellationToken cancellationToken = default)
    {
        var (targetMovies, targetSeries, count) = ResolveQuotas(request, config);
        var minEpisodes = request.MinEpisodes > 0 ? request.MinEpisodes : config.RecommendationDefaultMinEpisodes;
        var audioPref = string.IsNullOrWhiteSpace(request.AudioPreference) ? config.RecommendationDefaultLanguage : request.AudioPreference;
        var mediaType = ResolveMediaType(request, config, targetMovies, targetSeries);
        request.MediaType = mediaType;

        var source = (request.Source ?? string.Empty).Trim().ToLowerInvariant();
        var isLocalOnly = request.LocalOnly ?? (source == "local" || (string.IsNullOrEmpty(source) && config.RecommendationDefaultLocalOnly));
        if (!string.IsNullOrWhiteSpace(request.Surface))
        {
            _cacheStore?.RecordFeatureAccess(request.UserId, request.Surface);
        }

        var profile = prebuiltProfile ?? _tasteService.BuildProfile(request.UserId, request.LibraryIds, config, request.LibraryNames, request.ExcludedTags);
        var dismissed = _dismissalStore.GetDismissed(request.UserId);
        var franchisePatterns = FranchiseMatcher.BuildFranchisePatterns(dismissed);
        var excludeInProgress = request.ExcludeInProgress ?? config.RecommendationExcludeInProgress;
        var enableEarlyDropPenalty = request.EnableEarlyDropPenalty ?? config.RecommendationEnableEarlyDropPenalty;

        string? moodHash = null;
        if (!string.IsNullOrWhiteSpace(request.MoodPrompt) && _cacheStore != null)
        {
            moodHash = RecommendationCacheStore.ComputeMoodCacheKey(
                request.MoodPrompt,
                $"{mediaType}:local={isLocalOnly}:src={source}",
                string.Join(',', new[] { config.RecommendationExcludedGenres, request.ExcludedGenres }.Where(s => !string.IsNullOrWhiteSpace(s))),
                string.Join(',', new[] { config.RecommendationExcludedLanguages, request.ExcludedLanguages }.Where(s => !string.IsNullOrWhiteSpace(s))),
                request.MinYear ?? config.RecommendationMinYear,
                request.MaxYear ?? config.RecommendationMaxYear,
                request.MinRating ?? config.RecommendationMinRating);

            if (request.UseCache && !request.ForceRefresh)
            {
                var cachedMood = _cacheStore.GetMoodCached(request.UserId, moodHash);
                if (cachedMood != null)
                {
                    var liveExcluded = BuildExclusionSet(profile, dismissed, config, excludeInProgress);
                    cachedMood.Items = cachedMood.Items
                        .Where(i => !IsExcludedByTitleOrFranchise(i.Title, liveExcluded, franchisePatterns))
                        .Take(count)
                        .ToList();
                    cachedMood.CacheHit = true;
                    return cachedMood;
                }
            }
        }

        if (isLocalOnly)
        {
            return await GenerateLocalOnlyAsync(
                request,
                profile,
                dismissed,
                count,
                targetMovies,
                targetSeries,
                mediaType,
                config,
                cancellationToken).ConfigureAwait(false);
        }

        var useAi = source switch
        {
            "seerr" => false,
            "ai" => true,
            _ => config.EnableAiRecommendations
        };
        var allowDiscoveryFallback = source != "ai";
        var syncExclusions = _syncExclusionReader?.ReadExclusions(config) ?? SyncExclusions.Empty;
        var excludedSet = BuildExclusionSet(profile, dismissed, config, excludeInProgress, syncExclusions);
        var (_, effAnimePct) = ResolveEffectiveRatios(request, profile, config);
        var alreadySeenTitles = dismissed.Where(d => string.Equals(d.Reason, "already_seen", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.DismissedAtUtc).Select(d => d.Title).Take(6).ToList();

        var includeMovies = mediaType is "mix_all" or "movies" or "anime_movies" or "anime_mix" || targetMovies > 0;
        var includeSeries = mediaType is "mix_all" or "series" or "anime_series" or "anime_mix" or "mix" || targetSeries > 0;

        var dismissedKeySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dismissed)
        {
            AddExclusionKeys(dismissedKeySet, d.Title);
        }

        var userPrefs = _preferencesStore?.GetPreferences(request.UserId);
        var scoredCandidates = !useAi || config.RecommendationIncludeTrendingContext || config.RecommendationIncludeTmdbSimilar
            ? await _discoveryScorer.FetchCandidatesAsync(profile, mediaType, includeMovies, includeSeries, config, cancellationToken, request.MoodPrompt, enableEarlyDropPenalty, dismissedKeySet, userPrefs, syncExclusions, effAnimePct, alreadySeenTitles, franchisePatterns).ConfigureAwait(false)
            : new List<ScoredDiscoveryCandidate>();

        List<RecommendationItem> items;
        string modelUsed;

        if (useAi)
        {
            try
            {
                if (scoredCandidates.Count >= 6)
                {
                    (items, modelUsed) = await RunGroundedHybridSeerrRerankAsync(request, profile, dismissed, scoredCandidates, excludedSet, count, mediaType, config, cancellationToken, franchisePatterns).ConfigureAwait(false);
                }
                else
                {
                    (items, modelUsed) = await RunAiRecommendationsWithRetryAsync(request, profile, dismissed, scoredCandidates, excludedSet, targetMovies, targetSeries, count, mediaType, minEpisodes, audioPref, config, cancellationToken).ConfigureAwait(false);
                }

                if (allowDiscoveryFallback && items.Count < count && scoredCandidates.Count > 0)
                {
                    var existing = new HashSet<string>(items.Select(i => NormalizeTitleKey(i.Title)), StringComparer.OrdinalIgnoreCase);
                    var remMovies = Math.Max(0, targetMovies - items.Count(i => string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
                    var remSeries = Math.Max(0, targetSeries - items.Count(i => !string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
                    var fallback = SeerrDiscoveryScorer.SelectFallbackItems(scoredCandidates, excludedSet, existing, request, config, remMovies, remSeries, count - items.Count, profile, franchisePatterns);
                    items.AddRange(fallback);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "OmniRoute AI recommendation failed; falling back to taste-scored TMDb/Seerr discovery.");
                if (scoredCandidates.Count == 0)
                {
                    scoredCandidates = await _discoveryScorer.FetchCandidatesAsync(profile, mediaType, includeMovies, includeSeries, config, cancellationToken, request.MoodPrompt, enableEarlyDropPenalty, dismissedKeySet, userPrefs, syncExclusions, effAnimePct, alreadySeenTitles, franchisePatterns).ConfigureAwait(false);
                }

                items = SeerrDiscoveryScorer.SelectFallbackItems(scoredCandidates, excludedSet, null, request, config, targetMovies, targetSeries, count, profile, franchisePatterns);
                modelUsed = "tmdb-seerr-fallback";
            }
        }
        else
        {
            items = SeerrDiscoveryScorer.SelectFallbackItems(scoredCandidates, excludedSet, null, request, config, targetMovies, targetSeries, count, profile, franchisePatterns);
            modelUsed = source == "seerr" ? "tmdb-seerr" : "tmdb-seerr-only (AI disabled)";
        }

        var response = new RecommendationResponse
        {
            UserId = profile.UserId,
            Username = profile.Username,
            AnalyzedLibraries = profile.AnalyzedLibraries,
            Items = items,
            ModelUsed = modelUsed,
            TasteSummary = BuildTasteSummary(profile),
            GeneratedAtUtc = DateTime.UtcNow,
            CacheHit = false
        };

        if (moodHash != null && _cacheStore != null)
        {
            _cacheStore.SaveMoodCached(profile.UserId, profile.Username, moodHash, response);
        }

        return response;
    }

    private async Task<(List<RecommendationItem> Items, string ModelUsed)> RunAiRecommendationsWithRetryAsync(
        RecommendationRequest request,
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        List<ScoredDiscoveryCandidate> scoredCandidates,
        HashSet<string> excludedSet,
        int targetMovies,
        int targetSeries,
        int count,
        string mediaType,
        int minEpisodes,
        string audioPref,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var modelName = string.IsNullOrWhiteSpace(config.OmniRouteModel) ? "chat-cascade" : config.OmniRouteModel;
        var hasExplicitQuotas = request.MovieCount.HasValue || request.SeriesCount.HasValue;
        var trendingHints = scoredCandidates
            .Where(c => !IsTitleExcluded(c.Item.Title, excludedSet) && (c.MatchedSeeds.Count > 0 || c.GenreAffinity >= 0.25 || c.IsAnime))
            .Select(c => c.Item.Title)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(25)
            .ToList();

        var accepted = new List<RecommendationItem>();
        var acceptedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rejectedNotes = new List<string>();

        for (var round = 0; round < 2; round++)
        {
            var remMovies = Math.Max(0, targetMovies - accepted.Count(i => string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
            var remSeries = Math.Max(0, targetSeries - accepted.Count(i => !string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
            var needed = count - accepted.Count;
            if (needed <= 0)
            {
                break;
            }

            var buffer = round == 0 ? 2 : 4;
            var requestCount = Math.Min(needed + buffer, round == 0 ? 22 : 20);
            int? promptMovieQuota = null;
            int? promptSeriesQuota = null;
            if (hasExplicitQuotas)
            {
                var extraMovies = remMovies > 0 && remSeries == 0
                    ? requestCount - remMovies
                    : (remMovies > 0 ? Math.Min(Math.Max(0, requestCount - needed) / 2, Math.Max(0, 20 - remMovies)) : 0);
                var extraSeries = remSeries > 0
                    ? Math.Max(0, (requestCount - needed) - extraMovies)
                    : 0;
                if (remMovies > 0 && remSeries == 0)
                {
                    extraSeries = 0;
                }

                promptMovieQuota = remMovies + extraMovies;
                promptSeriesQuota = remSeries + extraSeries;
                requestCount = promptMovieQuota.Value + promptSeriesQuota.Value;
            }

            var (systemPrompt, userPrompt) = BuildPrompts(
                profile,
                dismissed,
                trendingHints,
                requestCount,
                mediaType,
                minEpisodes,
                audioPref,
                request.MoodPrompt,
                request.MinYear ?? config.RecommendationMinYear,
                promptMovieQuota,
                promptSeriesQuota,
                round > 0 ? rejectedNotes : null);

            var rawContent = await _chatClient.CompleteAsync(config, systemPrompt, userPrompt, cancellationToken).ConfigureAwait(false);
            var parsedItems = ParseRecommendations(rawContent);
            if (parsedItems.Count == 0)
            {
                _logger.LogWarning(
                    "AI recommendation round {Round} returned 0 parseable items (model={Model}, rawLen={Len}, preview={Preview}).",
                    round + 1,
                    modelName,
                    rawContent?.Length ?? 0,
                    TruncatePreview(rawContent, 180));
                continue;
            }

            var candidatesToEnrich = new List<RecommendationItem>();
            foreach (var item in parsedItems)
            {
                if (string.IsNullOrWhiteSpace(item.Title) || TasteProfileHelpers.IsJunkTitle(item.Title))
                {
                    continue;
                }

                var key = NormalizeTitleKey(item.Title);
                if (acceptedKeys.Contains(key))
                {
                    continue;
                }

                if (IsExcludedByTitleOrFranchise(item.Title, excludedSet, FranchiseMatcher.BuildFranchisePatterns(dismissed)))
                {
                    rejectedNotes.Add($"{item.Title} (already owned/watched/dismissed)");
                    continue;
                }

                candidatesToEnrich.Add(item);
                if (candidatesToEnrich.Count >= requestCount)
                {
                    break;
                }
            }

            if (candidatesToEnrich.Count == 0)
            {
                continue;
            }

            await Task.WhenAll(candidatesToEnrich.Select(item => EnrichItemAsync(item, mediaType, config, cancellationToken))).ConfigureAwait(false);

            var passing = new List<RecommendationItem>();
            foreach (var item in candidatesToEnrich)
            {
                if (PassesFilters(item, request, config))
                {
                    passing.Add(item);
                }
                else
                {
                    rejectedNotes.Add($"{item.Title} (failed quality/genre/year filter)");
                }
            }

            var roundPicked = SelectWithQuotas(passing, request, remMovies, remSeries, needed, profile, config);
            foreach (var pick in roundPicked)
            {
                if (acceptedKeys.Add(NormalizeTitleKey(pick.Title)))
                {
                    accepted.Add(pick);
                }
            }

            if (accepted.Count >= count)
            {
                break;
            }
        }

        if (accepted.Count == 0)
        {
            _logger.LogWarning("AI recommendation produced 0 valid items after retry (model={Model}, rejected={Rejected}).", modelName, rejectedNotes.Count);
            modelName = $"{modelName} (0 valid items)";
        }

        return (accepted, modelName);
    }

    /// <summary>
    /// Automatically provisions top AI/TMDb/Seerr recommendations for configured target users according to
    /// <see cref="PluginConfiguration.AutoRecommendDeliveryMode"/> and <see cref="PluginConfiguration.AutoRecommendDryRun"/>.
    /// </summary>
    public async Task<int> RunAutoProvisionAsync(PluginConfiguration config, CancellationToken cancellationToken = default)
    {
        if (!config.EnableAutoRecommendProvisioning)
        {
            return 0;
        }

        var allUsers = _tasteService.GetUsersWithLibraries(config);
        if (allUsers.Count == 0)
        {
            _logger.LogInformation("Auto-recommend skipped: no Jellyfin users found.");
            return 0;
        }

        var targetUsers = ResolveTargetUsers(allUsers, config);
        var count = Math.Clamp(config.AutoRecommendCount, 1, 20);
        var mediaScope = string.IsNullOrWhiteSpace(config.RecommendationDefaultMediaType) ? "mix_all" : config.RecommendationDefaultMediaType;
        var deliveryMode = (config.AutoRecommendDeliveryMode ?? "auto").Trim().ToLowerInvariant();
        var totalProvisioned = 0;

        foreach (var targetUserId in targetUsers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await GenerateAsync(new RecommendationRequest
            {
                UserId = targetUserId,
                Count = count,
                MediaType = mediaScope,
                MinEpisodes = config.RecommendationDefaultMinEpisodes,
                AudioPreference = config.RecommendationDefaultLanguage,
                DryRun = config.AutoRecommendDryRun
            }, config, cancellationToken).ConfigureAwait(false);

            if (config.AutoRecommendDryRun)
            {
                _logger.LogInformation(
                    "Auto-recommend DRY RUN for {User}: {Count} candidates -> {Titles}",
                    response.Username,
                    response.Items.Count,
                    string.Join(", ", response.Items.Select(i => i.Title)));
                continue;
            }

            var provisioned = 0;
            foreach (var item in response.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var useSeerr = deliveryMode is "seerr" or "both" || (deliveryMode == "auto" && !item.IsAnime);
                    var useInternal = deliveryMode is "internal" or "both" || (deliveryMode == "auto" && item.IsAnime);

                    if (useSeerr && item.TmdbId.HasValue)
                    {
                        await _seerrBridge.RequestMediaAsync(item.Title, item.TmdbId.Value, item.MediaType, config, cancellationToken).ConfigureAwait(false);
                    }

                    if (useInternal)
                    {
                        await _requestService.SubmitRequestAsync(item.Title, item.Slug, deliveryMode == "both" ? item.TmdbId : null, response.Username, cancellationToken).ConfigureAwait(false);
                    }

                    _dismissalStore.AddDismissal(targetUserId, item.Title, "auto_requested");
                    provisioned++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Auto-provision failed for recommended title {Title}", item.Title);
                }
            }

            totalProvisioned += provisioned;
            _logger.LogInformation("Auto-recommend provisioned {Count} titles for {User} via mode {Mode}.", provisioned, response.Username, deliveryMode);
        }

        return totalProvisioned;
    }
}
