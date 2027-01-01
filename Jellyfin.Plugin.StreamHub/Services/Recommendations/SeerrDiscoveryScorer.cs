using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Scored Seerr/TMDb/Jikan candidate with seed provenance, enriched metadata, and Spec v2.1 taste score.
/// </summary>
public sealed class ScoredDiscoveryCandidate
{
    public required AnimeDiscoverItem Item { get; set; }
    public double Score { get; set; }
    public double GenreAffinity { get; set; }
    public bool IsAnime { get; set; }
    public int? MatchPercent { get; set; }
    public int? RuntimeMinutes { get; set; }
    public int? EpisodeCount { get; set; }
    public List<string> Genres { get; set; } = new();
    public List<string> StreamingProviders { get; set; } = new();
    public HashSet<string> MatchedSeeds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool FromSeedRecommendation { get; set; }
}

/// <summary>
/// Fetches, 100%-deduplicates, enriches (DE watchProviders + runtime), and TasteScorer-ranks Seerr/TMDb/Jikan candidates.
/// </summary>
public sealed partial class SeerrDiscoveryScorer
{
    private const int MaxEnrichCandidates = 60;
    private const int EnrichConcurrency = 6;

    private readonly SeerrBridgeService _seerrBridge;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;

    public SeerrDiscoveryScorer(
        SeerrBridgeService seerrBridge,
        IHttpClientFactory httpClientFactory,
        ILogger logger)
    {
        _seerrBridge = seerrBridge;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<List<ScoredDiscoveryCandidate>> FetchCandidatesAsync(
        UserTasteProfile profile,
        string mediaScope,
        bool includeMovies,
        bool includeSeries,
        PluginConfiguration config,
        CancellationToken cancellationToken,
        string? moodPrompt = null,
        bool enableEarlyDropPenalty = true,
        HashSet<string>? dismissedSet = null,
        UserRecommendationPreferences? userPrefs = null,
        SyncExclusions? syncExclusions = null,
        int? effectiveAnimePct = null,
        IReadOnlyList<string>? alreadySeenTitles = null)
    {
        var tasteSummary = profile.ToTasteSummary();
        var profileConfig = BuildProfileConfig(config, enableEarlyDropPenalty);
        var byKey = new Dictionary<string, ScoredDiscoveryCandidate>(StringComparer.OrdinalIgnoreCase);
        var animeOnly = mediaScope is "anime_series" or "anime_movies" or "anime_mix";
        var allowAnime = effectiveAnimePct != 0;
        var includeAnime = allowAnime && mediaScope is "mix_all" or "anime_series" or "anime_movies" or "anime_mix" or "mix";

        void AddCandidate(AnimeDiscoverItem item, double baseBonus, string? seedTitle = null, bool isRec = false)
        {
            if (string.IsNullOrWhiteSpace(item.Title) || item.AlreadyInSeerr || TasteProfileHelpers.IsJunkTitle(item.Title))
            {
                return;
            }

            var normType = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
            int? tmdbId = string.Equals(item.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(item.Id, out var parsed) ? parsed : null;

            // 100% pre-filter against ALL owned/watched/rated/dismissed/sync-excluded titles, franchises, and TMDb IDs.
            if (UserTasteProfileService.IsOwnedOrRated(profile, item.Title, tmdbId, normType))
            {
                return;
            }

            if (syncExclusions != null && syncExclusions.IsExcluded(item.Title, tmdbId))
            {
                return;
            }

            if (dismissedSet != null && AiRecommendationService.IsTitleExcluded(item.Title, dismissedSet))
            {
                return;
            }

            var genres = TasteProfileHelpers.MapTmdbGenreIds(item.GenreIds);
            if (TasteProfileHelpers.HasUnrequestedNoiseGenre(genres, moodPrompt))
            {
                return;
            }

            var isAnime = TasteProfileHelpers.IsLikelyAnime(genres, item.OriginalLanguage, null, item.Source);
            if (!allowAnime && isAnime)
            {
                return;
            }

            if (animeOnly && !isAnime && !string.Equals(item.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var key = $"{normType}:{RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(item.Title))}";
            if (!byKey.TryGetValue(key, out var entry))
            {
                var ranked = ScoreWithTasteEngine(item, genres, isAnime, tmdbId, Array.Empty<string>(), tasteSummary, profileConfig, null);
                var adjust = RecommendationScoreAdjuster.ComputeTotalAdjustment(
                    item.Title, normType == "movie" ? "movie" : "series", item.Year, null, item.VoteCount ?? 0, profile, userPrefs, rating: item.Rating);
                var isUnverifiedConsumet = string.Equals(item.Source, "consumet", StringComparison.OrdinalIgnoreCase) && !item.Rating.HasValue && genres.Count == 0;
                var zeroMatchPenalty = string.IsNullOrWhiteSpace(seedTitle) && !isAnime && profile.GenreWeights.Count >= 3 && ranked.NormalizedGenres.Count > 0 &&
                                       TasteProfileHelpers.ComputeGenreAffinity(genres, profile.GenreWeights) < 0.05 ? -10.0 : 0.0;
                entry = new ScoredDiscoveryCandidate
                {
                    Item = item,
                    Genres = genres,
                    GenreAffinity = TasteProfileHelpers.ComputeGenreAffinity(genres, profile.GenreWeights),
                    IsAnime = isAnime,
                    Score = ranked.Score + adjust + baseBonus + (isUnverifiedConsumet ? -25.0 : 0.0) + zeroMatchPenalty,
                    FromSeedRecommendation = isRec
                };
                byKey[key] = entry;
            }
            else
            {
                entry.Score += Math.Max(2.0, baseBonus * 0.35);
                if (isRec) entry.FromSeedRecommendation = true;
            }

            if (!string.IsNullOrWhiteSpace(seedTitle))
            {
                entry.MatchedSeeds.Add(seedTitle);
            }
        }

        // 1. Seed /recommendations & /similar across balanced movie + live-action TV + anime + external already_seen seeds.
        if (config.RecommendationIncludeTmdbSimilar && (profile.SeedTmdbItems.Count > 0 || (alreadySeenTitles?.Count > 0)))
        {
            var seeds = new List<(int TmdbId, string MediaType, string Title)>();
            if (includeMovies) seeds.AddRange(profile.SeedTmdbItems.Where(s => s.MediaType == "movie").Take(6));
            if (includeSeries) seeds.AddRange(profile.SeedTmdbItems.Where(s => s.MediaType != "movie").Take(8));

            if (alreadySeenTitles != null && alreadySeenTitles.Count > 0)
            {
                foreach (var extTitle in alreadySeenTitles.Where(t => !string.IsNullOrWhiteSpace(t)).Take(6))
                {
                    try
                    {
                        var hits = await _seerrBridge.SearchMediaAsync(extTitle, null, config, cancellationToken).ConfigureAwait(false);
                        var best = hits.FirstOrDefault(h => int.TryParse(h.Id, out var id) && id > 0);
                        if (best != null && int.TryParse(best.Id, out var extTmdb))
                        {
                            var mt = string.Equals(best.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv";
                            if ((mt == "movie" && includeMovies) || (mt != "movie" && includeSeries))
                            {
                                if (!seeds.Any(s => s.TmdbId == extTmdb && string.Equals(s.MediaType, mt, StringComparison.OrdinalIgnoreCase)))
                                {
                                    seeds.Add((extTmdb, mt, best.Title));
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogDebug(ex, "Seerr lookup failed for already_seen seed {Title}", extTitle);
                    }
                }
            }

            var seedTasks = seeds.Select(async seed =>
            {
                try
                {
                    var recs = await _seerrBridge.GetRecommendationsAsync(seed.TmdbId, seed.MediaType, config, cancellationToken).ConfigureAwait(false);
                    var sim = await _seerrBridge.GetSimilarAsync(seed.TmdbId, seed.MediaType, config, cancellationToken).ConfigureAwait(false);
                    return (seed.Title, recs, sim);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogDebug(ex, "Seerr seed fetch failed for {Title}", seed.Title);
                    return (seed.Title, recs: (IReadOnlyList<AnimeDiscoverItem>)Array.Empty<AnimeDiscoverItem>(), sim: (IReadOnlyList<AnimeDiscoverItem>)Array.Empty<AnimeDiscoverItem>());
                }
            });

            foreach (var res in await Task.WhenAll(seedTasks).ConfigureAwait(false))
            {
                foreach (var r in res.recs) AddCandidate(r, 8.0, res.Title, isRec: true);
                foreach (var s in res.sim) AddCandidate(s, 5.0, res.Title, isRec: false);
            }
        }

        // 2. Targeted genre/era/rating /discover pools (prevents 100%-anime monoculture).
        var minEraYear = profile.P25Year.HasValue ? Math.Max(1995, (int)Math.Floor(profile.P25Year.Value) - 4) : 2005;
        var topGenreNames = profile.GenreWeights
            .Where(kv => !string.Equals(kv.Key, "Animation", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(kv => kv.Value)
            .Select(kv => kv.Key)
            .Take(2)
            .ToList();

        var discoverTasks = new List<Task<(double Bonus, IReadOnlyList<AnimeDiscoverItem> Items)>>();
        if (includeMovies && mediaScope is not "anime_movies")
        {
            discoverTasks.Add(FetchDiscoverAsync("movie", config, cancellationToken, 1, null, null, null, null, "popularity.desc", 0.0));
            var mGenre = topGenreNames.Select(g => CanonicalGenreToTmdbMovieId.TryGetValue(g, out var id) ? (int?)id : null).FirstOrDefault(id => id.HasValue);
            if (mGenre.HasValue)
            {
                discoverTasks.Add(FetchDiscoverAsync("movie", config, cancellationToken, 1, mGenre.Value.ToString(CultureInfo.InvariantCulture), minEraYear, 7.3, null, "vote_average.desc", 4.0));
            }
        }

        if (includeSeries && mediaScope is not "anime_series")
        {
            discoverTasks.Add(FetchDiscoverAsync("tv", config, cancellationToken, 1, null, null, null, null, "popularity.desc", 0.0));
            var tvGenre = topGenreNames.Select(g => CanonicalGenreToTmdbTvId.TryGetValue(g, out var id) ? (int?)id : null).FirstOrDefault(id => id.HasValue);
            if (tvGenre.HasValue)
            {
                discoverTasks.Add(FetchDiscoverAsync("tv", config, cancellationToken, 1, tvGenre.Value.ToString(CultureInfo.InvariantCulture), minEraYear, 7.2, null, "vote_average.desc", 4.0));
            }
        }

        foreach (var batch in await Task.WhenAll(discoverTasks).ConfigureAwait(false))
        {
            foreach (var item in batch.Items) AddCandidate(item, batch.Bonus);
        }

        if (includeAnime)
        {
            await FetchAnimeCandidatesAsync(AddCandidate, config, cancellationToken).ConfigureAwait(false);
        }

        // 3. Select balanced top ~60 candidates and enrich details (DE watchProviders + runtime + episodes + ratings).
        var balancedTop = SelectBalancedForEnrichment(byKey.Values.ToList(), MaxEnrichCandidates, allowAnime);
        await EnrichAndRescoreAsync(balancedTop, profile, tasteSummary, profileConfig, config, cancellationToken, userPrefs, syncExclusions, allowAnime).ConfigureAwait(false);

        // Apply exclude policy for subscribed DE streaming providers after enrichment.
        var policy = (config.RecommendationStreamingProviderPolicy ?? "badge_only").Trim().ToLowerInvariant();
        if (policy == "exclude" && profileConfig.SubscribedStreamingProviders.Count > 0)
        {
            var subSet = new HashSet<string>(profileConfig.SubscribedStreamingProviders, StringComparer.OrdinalIgnoreCase);
            balancedTop = balancedTop
                .Where(c => !c.StreamingProviders.Any(p => subSet.Contains(p)))
                .ToList();
        }

        // Compute normalized MatchPercent across the final scored pool.
        AssignMatchPercents(balancedTop);
        return balancedTop.OrderByDescending(c => c.Score).ToList();
    }

    private async Task<(double Bonus, IReadOnlyList<AnimeDiscoverItem> Items)> FetchDiscoverAsync(
        string mediaType,
        PluginConfiguration config,
        CancellationToken ct,
        int page,
        string? genreIds,
        int? minYear,
        double? minRating,
        string? lang,
        string sortBy,
        double bonus)
    {
        var items = genreIds == null && minYear == null && minRating == null && lang == null
            ? await _seerrBridge.DiscoverMediaAsync(mediaType, config, ct, page, sortBy).ConfigureAwait(false)
            : await _seerrBridge.DiscoverMediaAsync(mediaType, config, ct, page, genreIds, minYear, minRating, lang, sortBy).ConfigureAwait(false);
        return (bonus, items);
    }

    private async Task EnrichAndRescoreAsync(
        List<ScoredDiscoveryCandidate> candidates,
        UserTasteProfile profile,
        UserTasteSummary tasteSummary,
        RecommendationProfileConfig profileConfig,
        PluginConfiguration config,
        CancellationToken ct,
        UserRecommendationPreferences? userPrefs = null,
        SyncExclusions? syncExclusions = null,
        bool allowAnime = true)
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey) || candidates.Count == 0)
        {
            return;
        }

        var policy = (config.RecommendationStreamingProviderPolicy ?? "badge_only").Trim().ToLowerInvariant();
        using var gate = new SemaphoreSlim(EnrichConcurrency, EnrichConcurrency);
        var tasks = candidates.Select(async c =>
        {
            if (!string.Equals(c.Item.Source, "seerr", StringComparison.OrdinalIgnoreCase) || !int.TryParse(c.Item.Id, out var tmdbId) || tmdbId <= 0)
            {
                return;
            }

            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var details = await _seerrBridge.FetchMediaDetailsAsync(tmdbId, c.Item.MediaType, config, ct).ConfigureAwait(false);
                if (details == null)
                {
                    return;
                }

                c.RuntimeMinutes = details.RuntimeMinutes;
                c.EpisodeCount = details.NumberOfEpisodes;
                c.StreamingProviders = details.StreamingProviders.ToList();
                if (details.Genres.Count > 0) c.Genres = details.Genres.ToList();
                c.Item = c.Item with
                {
                    Rating = details.Rating ?? c.Item.Rating,
                    VoteCount = details.VoteCount ?? c.Item.VoteCount,
                    OriginalLanguage = details.OriginalLanguage ?? c.Item.OriginalLanguage,
                    PosterUrl = details.PosterUrl ?? c.Item.PosterUrl,
                    Overview = !string.IsNullOrWhiteSpace(details.Overview) ? details.Overview : c.Item.Overview,
                    Year = details.Year ?? c.Item.Year
                };

                c.IsAnime = TasteProfileHelpers.IsLikelyAnime(c.Genres, c.Item.OriginalLanguage, null, c.Item.Source);
                var ranked = ScoreWithTasteEngine(c.Item, c.Genres, c.IsAnime, tmdbId, c.StreamingProviders, tasteSummary, profileConfig, c.EpisodeCount);
                var normMediaType = string.Equals(c.Item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
                var adjust = RecommendationScoreAdjuster.ComputeTotalAdjustment(
                    c.Item.Title, normMediaType, c.Item.Year, c.EpisodeCount, c.Item.VoteCount ?? 0, profile, userPrefs, rating: c.Item.Rating);
                var seedBoost = RecommendationScoreAdjuster.ComputeSeedBoost(c.FromSeedRecommendation, c.MatchedSeeds.Count);
                var providerAdj = policy == "demote" && HasSubscribedProvider(c.StreamingProviders, profileConfig.SubscribedStreamingProviders)
                    ? TasteScorer.SubscribedProviderDemotePenalty
                    : 0.0;
                c.Score = ranked.Score + adjust + seedBoost + providerAdj;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Seerr details enrichment failed for {Title}", c.Item.Title);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        // Post-enrichment safeguard against canonical title/franchise aliases, sync exclusions, or anime when 0%.
        candidates.RemoveAll(c =>
        {
            int? tmdbId = string.Equals(c.Item.Source, "seerr", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Item.Id, out var id) ? id : null;
            return UserTasteProfileService.IsOwnedOrRated(profile, c.Item.Title, tmdbId, c.Item.MediaType)
                   || (syncExclusions != null && syncExclusions.IsExcluded(c.Item.Title, tmdbId))
                   || (!allowAnime && c.IsAnime);
        });
    }

    private static RankedRecommendation ScoreWithTasteEngine(
        AnimeDiscoverItem item,
        IReadOnlyList<string> genres,
        bool isAnime,
        int? tmdbId,
        IReadOnlyList<string> streamingProviders,
        UserTasteSummary summary,
        RecommendationProfileConfig cfg,
        int? episodeCount = null)
    {
        var candidate = new RecommendationCandidate
        {
            Title = item.Title,
            MediaType = string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "series",
            Rating = item.Rating,
            VoteCount = item.VoteCount ?? 0,
            Genres = genres,
            OriginalLanguage = item.OriginalLanguage,
            HasOverview = !string.IsNullOrWhiteSpace(item.Overview),
            TmdbId = tmdbId,
            IsLocalLibrary = false,
            IsAnime = isAnime,
            EpisodeCount = episodeCount,
            Year = item.Year,
            StreamingProviders = streamingProviders
        };
        return TasteScorer.Score(candidate, summary, cfg);
    }

    private async Task FetchAnimeCandidatesAsync(
        Action<AnimeDiscoverItem, double, string?, bool> addCandidate,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var jikanAdded = false;
        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            using var resp = await client.GetAsync("https://api.jikan.moe/v4/top/anime?filter=airing&limit=20", cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in data.EnumerateArray())
                    {
                        var title = el.TryGetProperty("title_english", out var te) && te.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(te.GetString())
                            ? te.GetString()!
                            : (el.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty);
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        var malId = el.TryGetProperty("mal_id", out var idEl) ? idEl.GetInt32().ToString(CultureInfo.InvariantCulture) : title;
                        double? score = el.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : null;
                        int? year = el.TryGetProperty("year", out var yr) && yr.ValueKind == JsonValueKind.Number ? yr.GetInt32() : null;
                        int? scoredBy = el.TryGetProperty("scored_by", out var sb) && sb.ValueKind == JsonValueKind.Number ? sb.GetInt32() : null;
                        string? synopsis = el.TryGetProperty("synopsis", out var syn) && syn.ValueKind == JsonValueKind.String ? syn.GetString() : null;
                        addCandidate(new AnimeDiscoverItem(malId, title, synopsis, null, score, year, "jikan", SeerrBridgeService.ToSlug(title), MediaType: "tv", VoteCount: scoredBy, OriginalLanguage: "ja"), 3.0, null, false);
                        jikanAdded = true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Jikan trending anime fetch failed.");
        }

        if (!jikanAdded)
        {
            try
            {
                var discovered = await _seerrBridge.DiscoverAnimeAsync(null, config, cancellationToken).ConfigureAwait(false);
                foreach (var d in discovered.Where(d => !d.AlreadyInSeerr && string.Equals(d.OriginalLanguage, "ja", StringComparison.OrdinalIgnoreCase)))
                {
                    addCandidate(d, 3.0, null, false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Seerr/Jikan trending discovery failed.");
            }
        }
    }
}
