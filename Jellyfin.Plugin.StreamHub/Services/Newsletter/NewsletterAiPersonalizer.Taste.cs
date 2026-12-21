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

internal sealed partial class NewsletterAiPersonalizer
{
    private async Task<List<NewsletterRecommendation>> GenerateWatchNextRecommendationsAsync(
        User user,
        string tasteSummary,
        HashSet<string> topGenres,
        HashSet<string> excludeIds,
        PluginConfiguration config,
        string? jellyfinUrl,
        Func<BaseItem, bool, CancellationToken, Task<string?>>? resolvePosterAsync,
        CancellationToken cancellationToken)
    {
        var result = new List<NewsletterRecommendation>();
        if (_chatClient == null || _userDataManager == null)
        {
            return result;
        }

        try
        {
            var isDe = string.Equals(config.NewsletterLanguage, "de", StringComparison.OrdinalIgnoreCase);
            var excludedGenres = (config.NewsletterExcludedGenres ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var excludedPaths = (config.NewsletterExcludedPaths ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var pool = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
                Recursive = true,
                IsVirtualItem = false,
                DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
            });

            var candidates = pool
                .Where(item => !excludeIds.Contains(item.Id.ToString("N")))
                .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                .Where(item =>
                {
                    var ud = _userDataManager.GetUserData(user, item);
                    return ud == null || !ud.Played;
                })
                .Where(item => item.Genres == null || !item.Genres.Any(g => excludedGenres.Contains(g)))
                .Where(item => string.IsNullOrWhiteSpace(item.Path) || !excludedPaths.Any(p => item.Path.Contains(p, StringComparison.OrdinalIgnoreCase)))
                .Select(item =>
                {
                    var overlap = item.Genres?.Count(g => topGenres.Contains(g)) ?? 0;
                    var score = (overlap * 15.0) + (item.CommunityRating ?? 0.0) * 2.0;
                    return (Item: item, Score: score);
                })
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Item.ProductionYear ?? 0)
                .Take(24)
                .Select(x => x.Item)
                .ToList();

            if (candidates.Count == 0)
            {
                return result;
            }

            var sb = new StringBuilder();
            var keyMap = new Dictionary<string, BaseItem>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                var key = $"r{i + 1}";
                keyMap[key] = c;
                var kind = c is MediaBrowser.Controller.Entities.Movies.Movie ? "M" : "S";
                var genres = c.Genres is { Length: > 0 } ? string.Join("/", c.Genres.Take(3)) : "-";
                var rating = c.CommunityRating is > 0 ? c.CommunityRating.Value.ToString("0.0", CultureInfo.InvariantCulture) : "-";
                sb.AppendLine($"{key}|{kind}|{c.Name}|{c.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}|{genres}|{rating}");
            }

            var langInstr = isDe ? "German (Deutsch)" : "English";
            var sys = $"Pick 4 to 6 unwatched movies/series that best fit this viewer's taste. Return ONLY compact JSON: {{\"picks\":[{{\"k\":\"r1\",\"why\":\"1 short sentence in {langInstr}\"}}]}}. No markdown.";
            var usr = $"Viewer: {user.Username}\n{tasteSummary}\nLibrary candidates:\n{sb}";
            var modelOverride = !string.IsNullOrWhiteSpace(config.NewsletterAiModel) ? config.NewsletterAiModel.Trim() : null;
            var raw = await _chatClient.CompleteAsync(
                config,
                sys,
                usr,
                cancellationToken,
                modelOverride: modelOverride,
                maxTokensOverride: 600,
                temperatureOverride: 0.4).ConfigureAwait(false);

            var match = Regex.Match(raw ?? string.Empty, @"\{[\s\S]*\}");
            if (!match.Success)
            {
                return result;
            }

            using var doc = JsonDocument.Parse(match.Value);
            if (!doc.RootElement.TryGetProperty("picks", out var picksEl) || picksEl.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var p in picksEl.EnumerateArray())
            {
                var k = p.TryGetProperty("k", out var kel) && kel.ValueKind == JsonValueKind.String ? kel.GetString()?.Trim() : null;
                var why = p.TryGetProperty("why", out var wel) && wel.ValueKind == JsonValueKind.String ? wel.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(k) || !keyMap.TryGetValue(k, out var item))
                {
                    continue;
                }

                var isMovie = item is MediaBrowser.Controller.Entities.Movies.Movie;
                var posterUrl = resolvePosterAsync != null
                    ? await resolvePosterAsync(item, isMovie, cancellationToken).ConfigureAwait(false)
                    : null;
                var mediaUrl = string.IsNullOrWhiteSpace(jellyfinUrl) ? null : $"{jellyfinUrl.TrimEnd('/')}/web/#/details?id={item.Id:N}";
                var extUrl = JellyfinNewsletterService.BuildExternalInfoUrl(item, isMovie);
                result.Add(new NewsletterRecommendation(
                    item.Name ?? "Unknown",
                    isMovie ? "Movie" : "Series",
                    item.ProductionYear,
                    item.CommunityRating,
                    posterUrl,
                    mediaUrl,
                    extUrl,
                    !string.IsNullOrWhiteSpace(why) ? why : (isDe ? "Passt zu deinem Geschmack." : "Matches your taste.")));
                if (result.Count >= 6)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Newsletter watch-next AI recommendations failed for user {User}; skipping section.", user.Username);
            return new List<NewsletterRecommendation>();
        }

        return result;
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
}
