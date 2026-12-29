using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Configuration;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.History;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Recommend;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Search;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.SearchLog;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Playlists;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Features.AiSearch.Api;

public partial class AiSearchController
{
    /// <summary>Returns AI-chosen library recommendations for the authenticated user's prompt.</summary>
    [HttpPost("Recommend")]
    [Authorize(AuthenticationSchemes = "CustomAuthentication")]
    [AiPopupEndpoint]
    public async Task<ActionResult> Recommend([FromBody] RecommendRequest request, CancellationToken cancellationToken)
    {
        var requestStartedAt = DateTime.UtcNow;
        var requestStopwatch = Stopwatch.StartNew();
        var c = Config;
        if (!c.Enabled)
        {
            return StatusCode(503, new { error = "AI search is disabled." });
        }

        if (!Configured(c))
        {
            return StatusCode(503, new { error = "AI search is not configured." });
        }

        if (request is null)
        {
            return BadRequest(new { error = "Missing request." });
        }

        var isSurprise = string.Equals(request.Mode, "surprise", StringComparison.OrdinalIgnoreCase);
        if (!isSurprise && string.IsNullOrWhiteSpace(request.Prompt))
        {
            return BadRequest(new { error = "Missing prompt." });
        }

        var userId = GetUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            return Unauthorized();
        }

        var maxResults = request.MaxResults is > 0 and <= 24 ? request.MaxResults.Value : c.MaxResults;
        var locale = c.ResolveLocale(request.Locale);
        var includeWatched = request.IncludeWatched ?? c.IncludeWatched;
        var personalize = request.Personalize ?? true;
        var isTv = string.Equals(request.Scope, "tv", StringComparison.OrdinalIgnoreCase);
        var exclude = ParseGuids(request.ExcludeItemIds);

        // "Show more" pagination sends the already-shown ids; only the first
        // page of a search is worth recording as a history entry.
        var record = exclude.Count == 0;
        var mode = isSurprise ? "surprise" : "normal";
        var historyPrompt = isSurprise ? string.Empty : request.Prompt!.Trim();
        var modelPrompt = isSurprise ? SurprisePrompt : historyPrompt;

        // A stable id tying an initial search to its "see more" follow-ups into one
        // conversation. The first page starts a new id; "see more" reuses the latest
        // matching history entry's id (each entry == one conversation). Sent to the
        // platform so its usage history can group the turns as a single thread.
        var conversationId = record
            ? Guid.NewGuid().ToString("N")
            : (_history.Load(userId).FirstOrDefault(e =>
                   string.Equals(e.Mode, mode, StringComparison.Ordinal) &&
                   string.Equals(e.Prompt, historyPrompt, StringComparison.Ordinal))?.Id
               ?? Guid.NewGuid().ToString("N"));

        // Retrieval first: the semantic paths only need the user's view of the
        // few dozen ids they return, not the whole library. Loading every item
        // of the scope with its user data (thousands of rows once episodes are
        // indexed) is left to the paths that actually pick from the full pool:
        // surprise mode and the catalog fallback.
        // Recommend discovery strictly returns Series/Movies, never individual episodes (S01E01).
        var scopeKinds = isTv
            ? new[] { BaseItemKind.Series }
            : new[] { BaseItemKind.Movie };

        List<BaseItem>? candidates = null;
        var usedSemantic = false;
        if (!isSurprise)
        {
            // Retrieval source: a remote search endpoint, or the local semantic
            // index. Either returns candidate items; both fall back to a catalog
            // slice when unavailable (not configured, or the call/embedding fails).
            candidates = IsRemoteRetrieval
                ? await RemoteSearchAsync(c, modelPrompt, user, scopeKinds, includeWatched, exclude, isTv, userId, user.Username, cancellationToken).ConfigureAwait(false)
                : await SemanticCandidatesAsync(c, modelPrompt, user, scopeKinds, includeWatched, exclude, isTv, cancellationToken).ConfigureAwait(false);
            usedSemantic = candidates is not null;
            if (usedSemantic)
            {
                _warmer.MarkUsed();
            }
        }

        LibraryView? view = null;
        if (candidates is null)
        {
            view = LoadLibraryView(user, scopeKinds, includeWatched, exclude, personalize);
            if (isSurprise)
            {
                // Surprise mode skips the semantic index (there is no query to
                // match) and hands the model a broad random slice. For TV scope,
                // restrict to series: surprising the user with a single episode
                // rather than a show to watch isn't the point of the feature.
                var surprisePool = isTv ? view.Pool.Where(item => item is Series).ToList() : view.Pool;
                if (isTv && surprisePool.Count == 0)
                {
                    surprisePool = view.All.Where(item => item is Series && !exclude.Contains(item.Id)).ToList();
                }

                candidates = CandidateSelector.Select(surprisePool, "random", Math.Max(10, c.MaxCatalogItems));
            }
            else
            {
                candidates = CandidateSelector.Select(view.Pool, c.SelectionStrategy, Math.Max(10, c.MaxCatalogItems));
            }
        }

        // Model disabled: return the retrieval matches directly, ranked as
        // retrieved, with no model call and no per-result reason.
        if (!c.UseModel)
        {
            return RetrievalOnly(candidates, maxResults, userId, historyPrompt, mode, record, conversationId, requestStartedAt, requestStopwatch);
        }

        // Resolve cast from live metadata only on the semantic path (≤ ~40
        // candidates); the fallback dump would mean hundreds of people lookups.
        var enriched = candidates
            .Select(item => new CandidateMovie(
                item,
                usedSemantic ? CastFormatter.Format(_libraryManager.GetPeople(item)) : string.Empty))
            .ToList();

        // Taste signals: already gathered by the full pass when one ran,
        // otherwise two small, capped queries.
        var favorites = new List<string>();
        var watched = new List<string>();
        if (personalize)
        {
            if (view is not null)
            {
                favorites = view.Favorites;
                watched = view.Watched;
            }
            else
            {
                (favorites, watched) = LoadTasteSignals(user, scopeKinds);
            }
        }

        // Apply shared StreamHub dismissals & unified explicit ratings (0-10 precedence over 1-5 stars).
        if (_dismissalStore != null)
        {
            var dismissedKeys = _dismissalStore.GetDismissed(userId)
                .Select(d => FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeTitleKey(d.Title))
                .Where(k => k.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (dismissedKeys.Count > 0)
            {
                enriched = enriched
                    .Where(item => !dismissedKeys.Contains(FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeTitleKey(item.Item.Name)))
                    .ToList();
            }
        }

        if (personalize && _unifiedRatings != null)
        {
            var unified = _unifiedRatings.ReadForUser(userId);
            foreach (var seed in unified.HighRatedSeeds.OrderByDescending(s => s.Rating).Take(10))
            {
                if (!string.IsNullOrWhiteSpace(seed.Title) && !favorites.Contains(seed.Title, StringComparer.OrdinalIgnoreCase))
                {
                    favorites.Insert(0, seed.Title);
                }
            }
        }

        // Distilled taste summary (silent): fed into the prompt when personalizing,
        // and lazily (re)built in the background as the user's taste drifts.
        var profileText = personalize ? _taste.Load(userId)?.Text : null;
        if (personalize)
        {
            MaybeRefreshProfile(c, userId, favorites, watched, locale);
        }

        return await RunRecommendation(c, modelPrompt, locale, maxResults, enriched, favorites, watched, usedSemantic, userId, historyPrompt, mode, record, conversationId, profileText, requestStartedAt, requestStopwatch, cancellationToken).ConfigureAwait(false);
    }

    // Regenerates the taste profile in the background when it is missing, older
    // than a week, or the user's favorite/watched signal has drifted enough.
    private void MaybeRefreshProfile(PluginConfiguration c, Guid userId, List<string> favorites, List<string> watched, string locale)
    {
        var signal = favorites.Count + watched.Count;
        if (signal < 3)
        {
            return;
        }

        var existing = _taste.Load(userId);
        if (existing is not null
            && DateTime.TryParse(existing.BuiltAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var built)
            && (DateTime.UtcNow - built).TotalDays < 7
            && Math.Abs((existing.FavCount + existing.WatchedCount) - signal) < 8)
        {
            return;
        }

        var favs = new List<string>(favorites);
        var seen = new List<string>(watched);
        _ = Task.Run(async () =>
        {
            try
            {
                var messages = PromptBuilder.BuildTasteProfileMessages(favs, seen, locale);
                var text = CleanProfileText(await _directChat.CompleteAsync(c, c.ChatEndpointUrl, c.ChatApiKey, c.Model, messages, CancellationToken.None).ConfigureAwait(false) ?? string.Empty);
                if (text.Length > 0)
                {
                    _taste.Save(userId, new TasteProfile
                    {
                        Text = text,
                        BuiltAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                        FavCount = favs.Count,
                        WatchedCount = seen.Count
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AiSearch: taste profile refresh failed.");
            }
        });
    }

    // One pass over the user's whole view of the scope: the watch-filtered
    // pool the catalog fallback and surprise mode pick from, plus taste
    // signals. Only those paths need it; semantic retrieval does not.
    private LibraryView LoadLibraryView(Jellyfin.Database.Implementations.Entities.User user, BaseItemKind[] scopeKinds, bool includeWatched, HashSet<Guid> exclude, bool personalize)
    {
        var all = _scope.Filter(Config, _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = scopeKinds,
            Recursive = true,
            IsVirtualItem = false
        }));

        var view = new LibraryView(all);
        foreach (var item in all)
        {
            if (string.IsNullOrWhiteSpace(item.Name))
            {
                continue;
            }

            var ud = _userDataManager.GetUserData(user, item);
            var played = ud?.Played ?? false;
            if (personalize && (ud?.IsFavorite ?? false) && view.Favorites.Count < 60)
            {
                view.Favorites.Add(TitleYear(item));
            }

            if (personalize && played && view.Watched.Count < 80)
            {
                view.Watched.Add(TitleYear(item));
            }

            if ((includeWatched || !played) && !exclude.Contains(item.Id))
            {
                view.Pool.Add(item);
            }
        }

        if (view.Pool.Count == 0)
        {
            view.Pool.AddRange(all.Where(m => !string.IsNullOrWhiteSpace(m.Name) && !exclude.Contains(m.Id)));
        }

        return view;
    }

    // Favorites and the most recently watched titles, for the prompt, without
    // walking the whole library: the database filters and caps both lists.
    private (List<string> Favorites, List<string> Watched) LoadTasteSignals(Jellyfin.Database.Implementations.Entities.User user, BaseItemKind[] scopeKinds)
    {
        var favorites = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = scopeKinds,
            Recursive = true,
            IsVirtualItem = false,
            IsFavorite = true,
            Limit = 60,
            OrderBy = new[] { (ItemSortBy.SortName, SortOrder.Ascending) },
            DtoOptions = new DtoOptions(false)
        });
        var watched = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = scopeKinds,
            Recursive = true,
            IsVirtualItem = false,
            IsPlayed = true,
            Limit = 80,
            OrderBy = new[] { (ItemSortBy.DatePlayed, SortOrder.Descending) },
            DtoOptions = new DtoOptions(false)
        });

        return (
            _scope.Filter(Config, favorites).Where(i => !string.IsNullOrWhiteSpace(i.Name)).Select(TitleYear).ToList(),
            _scope.Filter(Config, watched).Where(i => !string.IsNullOrWhiteSpace(i.Name)).Select(TitleYear).ToList());
    }

    // Maps ranked ids back to items the user may see, in rank order, applying
    // the exclude list and (unless asked otherwise) dropping watched titles.
    // Loading by id skips the library-access part of the user's query, so each
    // item is visibility-checked on its own as well.
    private List<BaseItem>? PickVisible(
        IEnumerable<Guid> rankedIds,
        Jellyfin.Database.Implementations.Entities.User user,
        BaseItemKind[] scopeKinds,
        bool includeWatched,
        HashSet<Guid> exclude,
        int maxRetrieve)
    {
        var excludedLibraries = _scope.ExcludedItemIds(Config);
        var ids = rankedIds.Where(id => !exclude.Contains(id) && !excludedLibraries.Contains(id)).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return null;
        }

        var items = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            ItemIds = ids,
            IncludeItemTypes = scopeKinds,
            Recursive = true,
            IsVirtualItem = false
        });

        var byId = new Dictionary<Guid, BaseItem>(items.Count);
        foreach (var item in items)
        {
            byId.TryAdd(item.Id, item);
        }

        if (scopeKinds.Contains(BaseItemKind.Series))
        {
            var missingSeriesIds = new HashSet<Guid>();
            foreach (var item in items)
            {
                if (item is Episode ep && ep.SeriesId != Guid.Empty && !byId.ContainsKey(ep.SeriesId))
                {
                    missingSeriesIds.Add(ep.SeriesId);
                }
            }

            if (missingSeriesIds.Count > 0)
            {
                var parentSeriesList = _libraryManager.GetItemList(new InternalItemsQuery(user)
                {
                    ItemIds = missingSeriesIds.ToArray(),
                    IncludeItemTypes = new[] { BaseItemKind.Series },
                    IsVirtualItem = false,
                    Recursive = true,
                    DtoOptions = new DtoOptions(false)
                });

                foreach (var s in parentSeriesList)
                {
                    byId.TryAdd(s.Id, s);
                }
            }
        }

        var primary = new List<BaseItem>();
        var secondary = new List<BaseItem>();
        var seen = new HashSet<Guid>();

        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var item))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.Name) || !item.IsVisibleStandalone(user))
            {
                continue;
            }

            if (!includeWatched && (_userDataManager.GetUserData(user, item)?.Played ?? false))
            {
                continue;
            }

            if (item is Series or Movie)
            {
                if (seen.Add(item.Id))
                {
                    primary.Add(item);
                }
            }
            else if (item is Episode ep)
            {
                if (seen.Add(ep.Id))
                {
                    secondary.Add(ep);
                }
            }
        }

        var picked = new List<BaseItem>(maxRetrieve);
        foreach (var item in primary)
        {
            picked.Add(item);
            if (picked.Count >= maxRetrieve)
            {
                break;
            }
        }

        var episodesPerSeries = new Dictionary<Guid, int>();
        foreach (var item in secondary)
        {
            if (picked.Count >= maxRetrieve)
            {
                break;
            }

            if (item is Episode ep)
            {
                var count = episodesPerSeries.GetValueOrDefault(ep.SeriesId, 0);
                if (count >= 2)
                {
                    continue;
                }

                episodesPerSeries[ep.SeriesId] = count + 1;
            }

            picked.Add(item);
        }

        return picked.Count > 0 ? picked : null;
    }

    // --- Direct mode: semantic retrieval over the plugin's own index. ---
}
