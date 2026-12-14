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
internal sealed class NewsletterAiPersonalizer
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

    public async Task<(List<NewsletterEntry> Movies, List<NewsletterEntry> Series)> PersonalizeAsync(
        User user,
        IReadOnlyList<NewsletterEntry> movies,
        IReadOnlyList<NewsletterEntry> series,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        if (_chatClient == null || (movies.Count == 0 && series.Count == 0))
        {
            return (movies.ToList(), series.ToList());
        }

        var maxTotal = Math.Clamp(config.NewsletterAiMaxCandidates > 0 ? config.NewsletterAiMaxCandidates : 24, 6, 40);
        var maxMovies = series.Count == 0 ? maxTotal : Math.Min(movies.Count, Math.Max(4, maxTotal / 2));
        var maxSeries = movies.Count == 0 ? maxTotal : Math.Min(series.Count, Math.Max(4, maxTotal - maxMovies));

        var sortMode = config.NewsletterHighlightSortMode ?? "rating_newest";
        var movieCandidates = NewsletterHtmlBuilder.SelectHighlights(movies, maxMovies, sortMode);
        var seriesCandidates = NewsletterHtmlBuilder.SelectHighlights(series, maxSeries, sortMode);

        var (tasteSummary, topGenres) = BuildCompactTasteSummary(user, config);
        if (string.IsNullOrWhiteSpace(tasteSummary))
        {
            return (movies.ToList(), series.ToList());
        }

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

        var systemPrompt = "Rate how well each movie/series matches this viewer's taste from 0 to 100. Return ONLY compact JSON: {\"scores\":{\"m1\":88,\"s1\":72}}. No markdown, no prose.";
        var userPrompt = $"Viewer: {user.Username}\n{tasteSummary}\nCandidates (key|type|title|year|genres|rating):\n{candidateSb}";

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
                maxTokensOverride: 512,
                temperatureOverride: 0.2).ConfigureAwait(false);
            scoresById = ParseScores(raw, indexToId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Newsletter AI scoring failed for user {User}; falling back to genre/rating heuristic.", user.Username);
            scoresById = BuildFallbackScores(movieCandidates.Concat(seriesCandidates), topGenres);
        }

        if (scoresById.Count == 0)
        {
            scoresById = BuildFallbackScores(movieCandidates.Concat(seriesCandidates), topGenres);
        }

        var updatedMovies = movies.Select(m => scoresById.TryGetValue(m.Id, out var sc) ? m with { AiMatchPercent = sc } : m).ToList();
        var updatedSeries = series.Select(s => scoresById.TryGetValue(s.Id, out var sc) ? s with { AiMatchPercent = sc } : s).ToList();
        return (updatedMovies, updatedSeries);
    }

    private (string Summary, HashSet<string> TopGenres) BuildCompactTasteSummary(User user, PluginConfiguration config)
    {
        var genreWeights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var watchedHits = new List<(int Weight, string Label)>();
        var dropped = new List<string>();

        if (_tasteService != null)
        {
            try
            {
                var tp = _tasteService.BuildProfile(user.Id, null, config);
                foreach (var hit in tp.CompletedHits.Take(12))
                {
                    watchedHits.Add((10, hit));
                }

                dropped.AddRange(tp.DroppedEarly.Take(5));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "TasteProfileService fallback for newsletter user {User}", user.Username);
            }
        }

        if (_userDataManager != null)
        {
            var playedItems = _libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
                Recursive = true,
                IsPlayed = true
            });

            foreach (var item in playedItems)
            {
                var ud = _userDataManager.GetUserData(user, item);
                var playCount = Math.Max(1, ud?.PlayCount ?? 1);
                var favBonus = ud?.IsFavorite == true ? 3 : 0;
                var weight = playCount + favBonus;

                foreach (var g in item.Genres ?? Array.Empty<string>())
                {
                    if (!string.IsNullOrWhiteSpace(g))
                    {
                        genreWeights[g] = genreWeights.GetValueOrDefault(g) + weight;
                    }
                }

                if (watchedHits.Count < 12 && !string.IsNullOrWhiteSpace(item.Name))
                {
                    var marker = ud?.IsFavorite == true ? "★" : string.Empty;
                    var countTag = playCount > 1 ? $" x{playCount}" : string.Empty;
                    watchedHits.Add((weight, $"{item.Name}{marker}{countTag}"));
                }
            }
        }

        var topGenresList = genreWeights.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key}({kv.Value})").ToList();
        var topGenreSet = genreWeights.OrderByDescending(kv => kv.Value).Take(6).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var topHits = watchedHits.OrderByDescending(h => h.Weight).Select(h => h.Label).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();

        if (topGenresList.Count == 0 && topHits.Count == 0)
        {
            return (string.Empty, topGenreSet);
        }

        var sb = new StringBuilder();
        if (topGenresList.Count > 0)
        {
            sb.AppendLine($"TopGenres: {string.Join(", ", topGenresList)}");
        }

        if (topHits.Count > 0)
        {
            sb.AppendLine($"Liked/Watched: {string.Join(", ", topHits)}");
        }

        if (dropped.Count > 0)
        {
            sb.AppendLine($"Dropped: {string.Join(", ", dropped)}");
        }

        return (sb.ToString().Trim(), topGenreSet);
    }

    internal static Dictionary<string, int> ParseScores(string raw, IReadOnlyDictionary<string, string> keyToId)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        var match = Regex.Match(raw, @"\{[\s\S]*\}");
        var json = match.Success ? match.Value : raw.Trim();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("scores", out var scoresEl) && scoresEl.ValueKind == JsonValueKind.Object)
            {
                root = scoresEl;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in root.EnumerateObject())
                {
                    if (!keyToId.TryGetValue(prop.Name.Trim(), out var itemId))
                    {
                        continue;
                    }

                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var val))
                    {
                        result[itemId] = Math.Clamp((int)Math.Round(val), 0, 100);
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String &&
                             double.TryParse(prop.Value.GetString()?.TrimEnd('%'), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                    {
                        result[itemId] = Math.Clamp((int)Math.Round(parsed), 0, 100);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Fall through to regex extraction
        }

        return result;
    }

    private static Dictionary<string, int> BuildFallbackScores(IEnumerable<NewsletterEntry> entries, HashSet<string> topGenres)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            var score = 50;
            if (e.Rating is > 0)
            {
                score += (int)Math.Round((e.Rating.Value - 6.0) * 8.0);
            }

            if (e.Genres is { Count: > 0 } && topGenres.Count > 0)
            {
                var overlap = e.Genres.Count(g => topGenres.Contains(g));
                score += overlap * 12;
            }

            result[e.Id] = Math.Clamp(score, 15, 98);
        }

        return result;
    }
}
