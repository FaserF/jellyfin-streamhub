using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Orchestrates unified AI + Trending recommendations using OmniRoute (optional),
/// user taste analysis, dismissal exclusions, Seerr/Jikan/Consumet discovery, and auto-provisioning.
/// </summary>
public partial class AiRecommendationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly UserTasteProfileService _tasteService;
    private readonly RecommendationDismissalStore _dismissalStore;
    private readonly OmniRouteChatClient _chatClient;
    private readonly SeerrBridgeService _seerrBridge;
    private readonly StreamRequestService _requestService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AiRecommendationService> _logger;

    private readonly SeerrDiscoveryScorer _discoveryScorer;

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
        ILogger<AiRecommendationService> logger)
    {
        _tasteService = tasteService;
        _dismissalStore = dismissalStore;
        _chatClient = chatClient;
        _seerrBridge = seerrBridge;
        _requestService = requestService;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _discoveryScorer = new SeerrDiscoveryScorer(seerrBridge, httpClientFactory, logger);
    }

    /// <summary>
    /// Generates enriched, personalized recommendations (AI + optional Trending context, with Trending fallback when AI is disabled/unavailable).
    /// </summary>
    public async Task<RecommendationResponse> GenerateAsync(
        RecommendationRequest request,
        PluginConfiguration config,
        CancellationToken cancellationToken = default)
    {
        var (targetMovies, targetSeries, count) = ResolveQuotas(request, config);
        var minEpisodes = request.MinEpisodes > 0 ? request.MinEpisodes : config.RecommendationDefaultMinEpisodes;
        var audioPref = string.IsNullOrWhiteSpace(request.AudioPreference) ? config.RecommendationDefaultLanguage : request.AudioPreference;
        var mediaType = ResolveMediaType(request, config, targetMovies, targetSeries);
        request.MediaType = mediaType;

        var source = (request.Source ?? string.Empty).Trim().ToLowerInvariant();
        var isLocalOnly = request.LocalOnly ?? (source == "local" || (string.IsNullOrEmpty(source) && config.RecommendationDefaultLocalOnly));
        var profile = _tasteService.BuildProfile(request.UserId, request.LibraryIds, config, request.LibraryNames);
        var dismissed = _dismissalStore.GetDismissed(request.UserId);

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

        var excludedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pokemon",
            "pokémon"
        };
        foreach (var raw in profile.AllOwnedTitles.Concat(dismissed.Select(d => d.Title)))
        {
            AddExclusionKeys(excludedSet, raw);
        }

        if (!string.IsNullOrWhiteSpace(config.ConsumetSubscribedShows))
        {
            foreach (var slug in config.ConsumetSubscribedShows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var readable = System.Text.RegularExpressions.Regex.Replace(slug, @"-\d+$", string.Empty).Replace('-', ' ').Trim();
                AddExclusionKeys(excludedSet, readable);
            }
        }

        if (!string.IsNullOrWhiteSpace(config.ConsumetExcludedShows))
        {
            foreach (var excludedToken in config.ConsumetExcludedShows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var readable = System.Text.RegularExpressions.Regex.Replace(excludedToken, @"-(?=[0-9a-f]*\d)[0-9a-f]{5}(?:-\d+)?$|-\d+$", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    .Replace('-', ' ')
                    .Trim();
                AddExclusionKeys(excludedSet, readable);
            }
        }

        var includeMovies = mediaType is "mix_all" or "movies" or "anime_movies" or "anime_mix" || targetMovies > 0;
        var includeSeries = mediaType is "mix_all" or "series" or "anime_series" or "anime_mix" or "mix" || targetSeries > 0;

        var scoredCandidates = !useAi || config.RecommendationIncludeTrendingContext || config.RecommendationIncludeTmdbSimilar
            ? await _discoveryScorer.FetchCandidatesAsync(profile, mediaType, includeMovies, includeSeries, config, cancellationToken).ConfigureAwait(false)
            : new List<ScoredDiscoveryCandidate>();

        List<RecommendationItem> items;
        string modelUsed;

        if (useAi)
        {
            try
            {
                var (systemPrompt, userPrompt) = BuildPrompts(
                    profile,
                    dismissed,
                    scoredCandidates.Select(t => t.Item.Title).ToList(),
                    Math.Min(count + 5, 25),
                    mediaType,
                    minEpisodes,
                    audioPref,
                    request.MoodPrompt,
                    request.MinYear ?? config.RecommendationMinYear,
                    request.MovieCount.HasValue || request.SeriesCount.HasValue ? targetMovies : null,
                    request.MovieCount.HasValue || request.SeriesCount.HasValue ? targetSeries : null);

                var rawContent = await _chatClient.CompleteAsync(config, systemPrompt, userPrompt, cancellationToken).ConfigureAwait(false);
                var parsedItems = ParseRecommendations(rawContent)
                    .Where(item => !string.IsNullOrWhiteSpace(item.Title) && !IsTitleExcluded(item.Title, excludedSet))
                    .Take(count * 2)
                    .ToList();
                modelUsed = string.IsNullOrWhiteSpace(config.OmniRouteModel) ? "chat-cascade" : config.OmniRouteModel;

                var enrichTasks = parsedItems.Select(item => EnrichItemAsync(item, mediaType, config, cancellationToken)).ToList();
                await Task.WhenAll(enrichTasks).ConfigureAwait(false);

                var filtered = parsedItems.Where(item => PassesFilters(item, request, config)).ToList();
                items = SelectWithQuotas(filtered, request, targetMovies, targetSeries, count);

                // Top up with TMDb/Seerr Similar & Discover if AI returned fewer passing items
                if (allowDiscoveryFallback && items.Count < count && scoredCandidates.Count > 0)
                {
                    var existing = new HashSet<string>(items.Select(i => i.Title), StringComparer.OrdinalIgnoreCase);
                    var remMovies = Math.Max(0, targetMovies - items.Count(i => string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
                    var remSeries = Math.Max(0, targetSeries - items.Count(i => !string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase)));
                    var fallback = SeerrDiscoveryScorer.SelectFallbackItems(
                        scoredCandidates,
                        excludedSet,
                        existing,
                        request,
                        config,
                        remMovies,
                        remSeries,
                        count - items.Count);
                    items.AddRange(fallback);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "OmniRoute AI recommendation failed; falling back to TMDb/Seerr discovery.");
                if (scoredCandidates.Count == 0)
                {
                    scoredCandidates = await _discoveryScorer.FetchCandidatesAsync(profile, mediaType, includeMovies, includeSeries, config, cancellationToken).ConfigureAwait(false);
                }

                items = SeerrDiscoveryScorer.SelectFallbackItems(scoredCandidates, excludedSet, null, request, config, targetMovies, targetSeries, count);
                modelUsed = "tmdb-seerr-fallback";
            }
        }
        else
        {
            items = SeerrDiscoveryScorer.SelectFallbackItems(scoredCandidates, excludedSet, null, request, config, targetMovies, targetSeries, count);
            modelUsed = source == "seerr" ? "tmdb-seerr" : "tmdb-seerr-only (AI disabled)";
        }

        return new RecommendationResponse
        {
            UserId = profile.UserId,
            Username = profile.Username,
            AnalyzedLibraries = profile.AnalyzedLibraries,
            Items = items,
            ModelUsed = modelUsed,
            GeneratedAtUtc = DateTime.UtcNow
        };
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

    private static List<Guid> ResolveTargetUsers(List<RecommendationUserInfo> allUsers, PluginConfiguration config)
    {
        var raw = config.AutoRecommendTargetUserIds?.Trim();
        if (string.Equals(raw, "*", StringComparison.Ordinal))
        {
            return allUsers.Select(u => u.Id).ToList();
        }

        if (!string.IsNullOrWhiteSpace(raw))
        {
            var parsed = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .Distinct()
                .ToList();
            if (parsed.Count > 0)
            {
                return parsed;
            }
        }

        if (Guid.TryParse(config.AutoRecommendTargetUserId, out var singleId) && singleId != Guid.Empty)
        {
            return new List<Guid> { singleId };
        }

        return new List<Guid> { allUsers[0].Id };
    }

    /// <summary>
    /// Builds the system and user prompts for OmniRoute.
    /// </summary>
    public static (string SystemPrompt, string UserPrompt) BuildPrompts(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        IReadOnlyList<string> trendingTitles,
        int count,
        string mediaType,
        int minEpisodes,
        string audioPref,
        string? moodPrompt,
        int minYear = 0,
        int? movieQuota = null,
        int? seriesQuota = null)
    {
        var systemPrompt =
            "You are an expert film, TV series, and anime curator. Analyze the user's Jellyfin watch history and return ONLY a valid JSON array of objects (no markdown prose outside JSON). " +
            "Each object must have: title (string), year (int), mediaType (\"series\" or \"movie\"), episodeCount (int or null for movies), audioInfo (string), reason (string, concise 1-2 sentences referencing their taste), genres (string array). " +
            "NEVER recommend any title from the owned or dismissed exclusion lists (including spin-offs, fan-edits like 'Kai', or alternate titles of owned franchises). Prioritize strong storytelling from episode 1 and high production value.";

        var sb = new StringBuilder();
        sb.AppendLine($"Return exactly {count} recommendations for user '{profile.Username}'.");
        sb.AppendLine($"Media type filter: {mediaType}.");
        if (movieQuota.HasValue || seriesQuota.HasValue)
        {
            sb.AppendLine($"STRICT QUOTA: Return {movieQuota ?? 0} movies (mediaType=\"movie\") and {seriesQuota ?? 0} series (mediaType=\"series\").");
        }
        else if (string.Equals(mediaType, "mix_all", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("IMPORTANT: Provide a balanced mix of Live-Action TV Series, Live-Action Movies, and Anime (at least 40% non-anime Live-Action if available) matching the user's taste for gripping storytelling and high production value.");
        }

        if (mediaType != "anime_movies" && mediaType != "movies")
        {
            sb.AppendLine($"Minimum episodes for series: {minEpisodes}+ episodes (unless it is a prestige miniseries or high-craft completed series).");
        }

        if (minYear > 0)
        {
            sb.AppendLine($"Minimum release year: {minYear} or newer (do NOT recommend anything released before {minYear}).");
        }

        sb.AppendLine($"Audio/Dub preference: {audioPref} (ensure recommended titles actually have this audio track available).");
        if (!string.IsNullOrWhiteSpace(moodPrompt))
        {
            sb.AppendLine($"Additional user mood/request: {moodPrompt.Trim()}");
        }

        sb.AppendLine();
        sb.AppendLine("Completed / Rewatched / Favorite hits:");
        sb.AppendLine(profile.CompletedHits.Count > 0 ? string.Join(", ", profile.CompletedHits) : "(none)");

        if (profile.DroppedEarly.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Started & dropped early (avoid similar pacing/flaws):");
            sb.AppendLine(string.Join(", ", profile.DroppedEarly));
        }

        if (trendingTitles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Currently Trending / Top-Airing candidates (prefer strong matches from this pool if they fit the user's taste, otherwise pick better classics):");
            sb.AppendLine(string.Join(", ", trendingTitles.Take(25)));
        }

        if (dismissed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("EXCLUSION LIST - Already seen / dismissed by user (NEVER recommend):");
            sb.AppendLine(string.Join(", ", dismissed.Select(d => $"{d.Title} ({d.Reason})")));
        }

        if (profile.AllOwnedTitles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("EXCLUSION LIST - Already owned in Jellyfin (NEVER recommend):");
            sb.AppendLine(string.Join(", ", profile.AllOwnedTitles.Take(250)));
        }

        return (systemPrompt, sb.ToString());
    }
}
