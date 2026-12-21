using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

internal sealed record SeerrRecipientInfo(string Email, string? JellyfinUserId, string? JellyfinUsername);

/// <summary>
/// Token-efficient per-recipient AI personalizer for the Jellyfin Newsletter.
/// Maps Seerr/configured recipient emails to Jellyfin users, summarizes their watch history,
/// play counts, and favorite genres into a compact prompt, and scores a bounded candidate set (0-100%).
/// </summary>
internal sealed partial class NewsletterAiPersonalizer
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager? _userManager;
    private readonly IUserDataManager? _userDataManager;
    private readonly UserTasteProfileService? _tasteService;
    private readonly OmniRouteChatClient? _chatClient;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;

    public NewsletterAiPersonalizer(
        ILibraryManager libraryManager,
        IUserManager? userManager,
        IUserDataManager? userDataManager,
        UserTasteProfileService? tasteService,
        OmniRouteChatClient? chatClient,
        IHttpClientFactory httpClientFactory,
        ILogger logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _tasteService = tasteService;
        _chatClient = chatClient;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<Dictionary<string, SeerrRecipientInfo>> FetchSeerrUserMapAsync(
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, SeerrRecipientInfo>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return map;
        }

        try
        {
            var client = _httpClientFactory.CreateClient();
            var url = $"{config.SeerrUrl.TrimEnd('/')}/api/v1/user?take=100";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("X-Api-Key", config.SeerrApiKey.Trim());
            using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return map;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return map;
            }

            foreach (var u in results.EnumerateArray())
            {
                var email = u.TryGetProperty("email", out var em) && em.ValueKind == JsonValueKind.String ? em.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
                {
                    continue;
                }

                var jfId = u.TryGetProperty("jellyfinUserId", out var jid) && jid.ValueKind == JsonValueKind.String ? jid.GetString()?.Trim() : null;
                var jfName = u.TryGetProperty("jellyfinUsername", out var jn) && jn.ValueKind == JsonValueKind.String ? jn.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(jfName) && u.TryGetProperty("username", out var un) && un.ValueKind == JsonValueKind.String)
                {
                    jfName = un.GetString()?.Trim();
                }

                map[email] = new SeerrRecipientInfo(email, jfId, jfName);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Newsletter: could not fetch Seerr user email mapping.");
        }

        return map;
    }

    public User? ResolveJellyfinUser(string recipientEmail, IReadOnlyDictionary<string, SeerrRecipientInfo> seerrMap)
    {
        if (_userManager == null)
        {
            return null;
        }

        var users = _userManager.GetUsers().ToList();
        if (users.Count == 0)
        {
            return null;
        }

        if (seerrMap.TryGetValue(recipientEmail, out var seerrInfo))
        {
            if (!string.IsNullOrWhiteSpace(seerrInfo.JellyfinUserId) && Guid.TryParse(seerrInfo.JellyfinUserId, out var jfGuid))
            {
                var byId = users.FirstOrDefault(u => u.Id == jfGuid);
                if (byId != null)
                {
                    return byId;
                }
            }

            if (!string.IsNullOrWhiteSpace(seerrInfo.JellyfinUsername))
            {
                var byName = users.FirstOrDefault(u => string.Equals(u.Username, seerrInfo.JellyfinUsername, StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                {
                    return byName;
                }
            }
        }

        var localPart = recipientEmail.Split('@')[0].Trim();
        var direct = users.FirstOrDefault(u => string.Equals(u.Username, localPart, StringComparison.OrdinalIgnoreCase));
        if (direct != null)
        {
            return direct;
        }

        return users.FirstOrDefault(u =>
            localPart.Contains(u.Username, StringComparison.OrdinalIgnoreCase) ||
            u.Username.Contains(localPart, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<(List<NewsletterEntry> Movies, List<NewsletterEntry> Series, List<NewsletterRecommendation> Recommendations)> PersonalizeAsync(
        User user,
        IReadOnlyList<NewsletterEntry> movies,
        IReadOnlyList<NewsletterEntry> series,
        PluginConfiguration config,
        string? jellyfinUrl = null,
        Func<BaseItem, bool, CancellationToken, Task<string?>>? resolvePosterAsync = null,
        CancellationToken cancellationToken = default)
    {
        if (_chatClient == null || string.IsNullOrWhiteSpace(config.OmniRouteBaseUrl) || (movies.Count == 0 && series.Count == 0))
        {
            return (movies.ToList(), series.ToList(), new List<NewsletterRecommendation>());
        }

        var tasteCtx = BuildCompactTasteSummary(user, config);
        if (string.IsNullOrWhiteSpace(tasteCtx.Summary))
        {
            return (movies.ToList(), series.ToList(), new List<NewsletterRecommendation>());
        }

        var maxTotal = Math.Clamp(config.NewsletterAiMaxCandidates > 0 ? config.NewsletterAiMaxCandidates : 40, 12, 60);
        var maxMovies = series.Count == 0 ? maxTotal : Math.Min(movies.Count, Math.Max(6, maxTotal / 2));
        var maxSeries = movies.Count == 0 ? maxTotal : Math.Min(series.Count, Math.Max(6, maxTotal - maxMovies));

        var movieCandidates = PreRankForTaste(movies, tasteCtx.GenreWeights, maxMovies);
        var seriesCandidates = PreRankForTaste(series, tasteCtx.GenreWeights, maxSeries);

        var candidateSb = new StringBuilder();
        var indexToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var idx = 1;
        foreach (var m in movieCandidates)
        {
            var key = $"m{idx++}";
            indexToId[key] = m.Id;
            var genres = m.Genres is { Count: > 0 } ? string.Join("/", m.Genres.Take(3)) : "-";
            var rating = m.Rating is > 0 ? m.Rating.Value.ToString("0.0", CultureInfo.InvariantCulture) : "-";
            candidateSb.AppendLine($"{key}|M|{m.Title}|{m.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}|{genres}|{rating}");
        }

        idx = 1;
        foreach (var s in seriesCandidates)
        {
            var key = $"s{idx++}";
            indexToId[key] = s.Id;
            var genres = s.Genres is { Count: > 0 } ? string.Join("/", s.Genres.Take(3)) : "-";
            var rating = s.Rating is > 0 ? s.Rating.Value.ToString("0.0", CultureInfo.InvariantCulture) : "-";
            candidateSb.AppendLine($"{key}|S|{s.Title}|{s.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}|{genres}|{rating}");
        }

        var systemPrompt = "Rate how well each movie/series matches this viewer's taste from 0 to 100. Return ONLY compact JSON: {\"scores\":{\"m1\":88,\"s1\":72}}. No markdown, no <think> tags, no prose.";
        var userPrompt = $"Viewer: {user.Username}\n{tasteCtx.Summary}\nCandidates (key|type|title|year|genres|rating):\n{candidateSb}";

        Dictionary<string, int> scoresById;
        try
        {
            var modelOverride = !string.IsNullOrWhiteSpace(config.NewsletterAiModel) ? config.NewsletterAiModel.Trim() : null;
            var raw = await _chatClient.CompleteAsync(
                config,
                systemPrompt,
                userPrompt,
                cancellationToken,
                modelOverride: modelOverride,
                maxTokensOverride: 768,
                temperatureOverride: 0.2).ConfigureAwait(false);
            scoresById = ParseScores(raw, indexToId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Newsletter AI scoring failed for user {User}; falling back to standard sorting.", user.Username);
            return (movies.ToList(), series.ToList(), new List<NewsletterRecommendation>());
        }

        if (scoresById.Count == 0)
        {
            _logger.LogWarning("Newsletter AI returned empty scores for user {User}; falling back to standard sorting.", user.Username);
            return (movies.ToList(), series.ToList(), new List<NewsletterRecommendation>());
        }

        var updatedMovies = movies.Select(m => scoresById.TryGetValue(m.Id, out var sc) ? m with { AiMatchPercent = sc } : m).ToList();
        var updatedSeries = series.Select(s => scoresById.TryGetValue(s.Id, out var sc) ? s with { AiMatchPercent = sc } : s).ToList();

        var existingIds = movies.Select(m => m.Id).Concat(series.Select(s => s.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recommendations = await GenerateWatchNextRecommendationsAsync(
            user,
            tasteCtx.Summary,
            tasteCtx.GenreWeights,
            tasteCtx.AnimeAffinityRatio,
            tasteCtx.StartedSeriesIds,
            existingIds,
            config,
            jellyfinUrl,
            resolvePosterAsync,
            cancellationToken).ConfigureAwait(false);

        return (updatedMovies, updatedSeries, recommendations);
    }

    private static List<NewsletterEntry> PreRankForTaste(
        IReadOnlyList<NewsletterEntry> items,
        IReadOnlyDictionary<string, double> genreWeights,
        int limit)
    {
        if (items.Count <= limit)
        {
            return items.ToList();
        }

        return items
            .Where(i => !TasteProfileHelpers.HasUnrequestedNoiseGenre(i.Genres, null))
            .OrderByDescending(i =>
            {
                var affinity = TasteProfileHelpers.ComputeGenreAffinity(i.Genres, genreWeights);
                var bayesian = TasteProfileHelpers.BayesianRating(i.Rating, i.Genres is { Count: > 0 } ? 150 : 25, priorMean: 6.8, confidenceVotes: 150.0);
                return (affinity * 28.0) + (bayesian * 5.0);
            })
            .ThenByDescending(i => i.AddedUtc)
            .Take(limit)
            .ToList();
    }

}
