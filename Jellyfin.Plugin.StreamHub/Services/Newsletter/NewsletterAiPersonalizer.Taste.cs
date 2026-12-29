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
using FaserF.Jellyfin.Common.Ai;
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
        Dictionary<string, double> genreWeights,
        double animeAffinityRatio,
        HashSet<Guid> startedSeriesIds,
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

            var tasteSummaryObj = new FaserF.Jellyfin.Common.Recommendations.UserTasteSummary
            {
                GenreWeights = genreWeights,
                AnimeAffinityRatio = animeAffinityRatio,
                SeriesAffinityRatio = 0.5
            };
            var scorerCfg = new FaserF.Jellyfin.Common.Recommendations.RecommendationProfileConfig
            {
                EarlyDropPenalty = config.RecommendationEnableEarlyDropPenalty
            };

            var candidates = pool
                .Where(item => !excludeIds.Contains(item.Id.ToString("N")))
                .Where(item => !startedSeriesIds.Contains(item.Id))
                .Where(item => !string.IsNullOrWhiteSpace(item.Name) && !TasteProfileHelpers.IsJunkTitle(item.Name))
                .Where(item =>
                {
                    var ud = _userDataManager.GetUserData(user, item);
                    return ud == null || (!ud.Played && ud.PlayCount == 0 && ud.PlaybackPositionTicks == 0);
                })
                .Where(item => item.Genres == null || !item.Genres.Any(g => excludedGenres.Contains(g)))
                .Where(item => !TasteProfileHelpers.HasUnrequestedNoiseGenre(item.Genres, null))
                .Where(item => string.IsNullOrWhiteSpace(item.Path) || !excludedPaths.Any(p => item.Path.Contains(p, StringComparison.OrdinalIgnoreCase)))
                .Select(item =>
                {
                    var hasMeta = item.Genres is { Length: > 0 } && !string.IsNullOrWhiteSpace(item.Overview);
                    var isAnime = TasteProfileHelpers.IsLikelyAnime(item.Genres, null, item.Path, null);
                    var cand = new FaserF.Jellyfin.Common.Recommendations.RecommendationCandidate
                    {
                        Title = item.Name ?? string.Empty,
                        MediaType = item is MediaBrowser.Controller.Entities.Movies.Movie ? "movie" : "series",
                        Rating = item.CommunityRating,
                        VoteCount = hasMeta ? 180 : 30,
                        Genres = item.Genres ?? Array.Empty<string>(),
                        HasOverview = !string.IsNullOrWhiteSpace(item.Overview),
                        IsLocalLibrary = true,
                        IsAnime = isAnime,
                        Year = item.ProductionYear
                    };
                    var ranked = FaserF.Jellyfin.Common.Recommendations.TasteScorer.Score(cand, tasteSummaryObj, scorerCfg);
                    return (Item: item, Score: ranked.Score);
                })
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Item.ProductionYear ?? 0)
                .Take(28)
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
            var sys = $"Pick 4 to 6 unwatched movies/series that best fit this viewer's taste. Return ONLY compact JSON: {{\"picks\":[{{\"k\":\"r1\",\"why\":\"1 short sentence in {langInstr}\"}}]}}. No markdown, no <think> tags.";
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

            var cleanedRaw = LlmJsonExtractor.CleanMessageContent(raw);
            var jsonPayload = LlmJsonExtractor.ExtractBalancedJsonArrayOrObject(cleanedRaw) ?? cleanedRaw;
            if (string.IsNullOrWhiteSpace(jsonPayload))
            {
                return result;
            }

            using var doc = JsonDocument.Parse(jsonPayload, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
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

    private sealed record NewsletterTasteContext(
        string Summary,
        Dictionary<string, double> GenreWeights,
        double AnimeAffinityRatio,
        HashSet<Guid> StartedSeriesIds);

    private NewsletterTasteContext BuildCompactTasteSummary(User user, PluginConfiguration config)
    {
        var genreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var watchedHits = new List<(double Weight, string Label)>();
        var inProgress = new List<string>();
        var dropped = new List<string>();
        var startedSeriesIds = new HashSet<Guid>();
        var animeRatio = 0.0;

        if (_tasteService != null)
        {
            try
            {
                var tp = _tasteService.BuildProfile(user.Id, null, config);
                foreach (var (g, w) in tp.GenreWeights)
                {
                    genreWeights[g] = genreWeights.GetValueOrDefault(g) + w;
                }

                animeRatio = tp.AnimeAffinityRatio;
                foreach (var sid in tp.StartedSeriesIds)
                {
                    startedSeriesIds.Add(sid);
                }

                foreach (var hit in tp.CompletedHits.Take(16))
                {
                    watchedHits.Add((15.0, hit));
                }

                inProgress.AddRange(tp.InProgressTitles.Take(10));
                dropped.AddRange(tp.DroppedEarly.Take(6));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "TasteProfileService fallback for newsletter user {User}", user.Username);
            }
        }

        if (_userDataManager != null && genreWeights.Count < 3)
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

                foreach (var g in TasteProfileHelpers.ExpandCanonicalGenres(item.Genres))
                {
                    if (!TasteProfileHelpers.DefaultNoiseGenres.Contains(g))
                    {
                        genreWeights[g] = genreWeights.GetValueOrDefault(g) + weight;
                    }
                }

                if (watchedHits.Count < 16 && !string.IsNullOrWhiteSpace(item.Name))
                {
                    var marker = ud?.IsFavorite == true ? "★" : string.Empty;
                    var countTag = playCount > 1 ? $" x{playCount}" : string.Empty;
                    watchedHits.Add((weight, $"{item.Name}{marker}{countTag}"));
                }
            }
        }

        var topGenresList = genreWeights.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key}({kv.Value:0.#})").ToList();
        var topHits = watchedHits.OrderByDescending(h => h.Weight).Select(h => h.Label).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList();

        if (topGenresList.Count == 0 && topHits.Count == 0)
        {
            return new NewsletterTasteContext(string.Empty, genreWeights, animeRatio, startedSeriesIds);
        }

        var sb = new StringBuilder();
        if (topGenresList.Count > 0)
        {
            sb.AppendLine($"TopGenres: {string.Join(", ", topGenresList)}");
        }

        if (animeRatio > 0)
        {
            sb.AppendLine($"AnimeAffinity: {(int)Math.Round(animeRatio * 100)}%");
        }

        if (topHits.Count > 0)
        {
            sb.AppendLine($"Liked/Watched: {string.Join(", ", topHits)}");
        }

        if (inProgress.Count > 0)
        {
            sb.AppendLine($"InProgress (do not re-recommend): {string.Join(", ", inProgress)}");
        }

        if (dropped.Count > 0)
        {
            sb.AppendLine($"Dropped: {string.Join(", ", dropped)}");
        }

        return new NewsletterTasteContext(sb.ToString().Trim(), genreWeights, animeRatio, startedSeriesIds);
    }

    private static string StripThinkAndFences(string? raw)
        => LlmJsonExtractor.CleanMessageContent(raw);

    internal static Dictionary<string, int> ParseScores(string raw, IReadOnlyDictionary<string, string> keyToId)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var cleaned = LlmJsonExtractor.CleanMessageContent(raw);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return result;
        }

        var json = LlmJsonExtractor.ExtractBalancedJsonArrayOrObject(cleaned) ?? cleaned;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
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
