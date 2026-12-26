using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Ai;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class RecommendationsV2AndAdaptiveCacheTests
{
    private sealed class CountingHttpHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"[]\"}}]}", Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private static (User User, Mock<IUserManager> Users, Mock<ILibraryManager> Libs, Mock<IUserDataManager> Data) CreateMockJellyfinWorld(
        CollectionFolder libFolder,
        List<BaseItem> topItems,
        List<BaseItem> episodes,
        Dictionary<Guid, UserItemData> userData)
    {
        var user = new User("viewer", "default", "default");
        var rootFolder = new Mock<Folder>();
        rootFolder.Setup(r => r.GetChildren(It.IsAny<User>(), It.IsAny<bool>()))
            .Returns(new List<BaseItem> { libFolder });

        var userMgr = new Mock<IUserManager>();
        userMgr.Setup(m => m.GetUserById(user.Id)).Returns(user);
        userMgr.Setup(m => m.GetUsers()).Returns(new[] { user });

        var libMgr = new Mock<ILibraryManager>();
        libMgr.Setup(m => m.GetUserRootFolder()).Returns(rootFolder.Object);
        libMgr.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns((InternalItemsQuery q) =>
            {
                if (q.IncludeItemTypes.Contains(BaseItemKind.Episode))
                {
                    return episodes;
                }

                return topItems;
            });

        var dataMgr = new Mock<IUserDataManager>();
        dataMgr.Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
            .Returns((User _, BaseItem item) => userData.TryGetValue(item.Id, out var ud) ? ud : new UserItemData { Key = item.Id.ToString("N") });

        return (user, userMgr, libMgr, dataMgr);
    }

    [Fact]
    public void CacheStore_PersistsSurfacesMoodCacheAndCooldown()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rec_cache_{Guid.NewGuid():N}.json");
        try
        {
            var userId = Guid.NewGuid();
            var now = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
            var store = new RecommendationCacheStore(tempPath);

            store.RecordFeatureAccess(userId, "launcher_home", now.AddHours(-2));
            store.RecordFeatureAccess(userId, "newsletter", now.AddHours(-1));

            var moodKey = RecommendationCacheStore.ComputeMoodCacheKey("cozy sci-fi", "mix_all");
            store.SaveMoodCached(userId, "alice", moodKey, new RecommendationResponse
            {
                UserId = userId,
                Username = "alice",
                Items = new List<RecommendationItem> { new() { Title = "Dark Matter", MediaType = "series" } }
            }, now);

            var reloaded = new RecommendationCacheStore(tempPath);
            Assert.Equal(now.AddHours(-1), reloaded.GetLastAnyFeatureAccessUtc(userId));
            Assert.NotNull(reloaded.GetMoodCached(userId, moodKey, TimeSpan.FromHours(24), now.AddHours(23)));

            reloaded.SaveEveningFeed(userId, "alice", new EveningFeedResponse
            {
                UserId = userId,
                Username = "alice",
                LocalLibraryPicks = new List<RecommendationItem> { new() { Title = "Andor", MediaType = "series" } }
            }, "hash1", 10, 2, "Active", aiCalled: true, wasForced: true, nowUtc: now);

            Assert.False(reloaded.CanForceRefresh(userId, TimeSpan.FromMinutes(15), now.AddMinutes(5)));
            Assert.True(reloaded.CanForceRefresh(userId, TimeSpan.FromMinutes(15), now.AddMinutes(20)));

            var status = reloaded.GetStatusSnapshot(now);
            Assert.Equal(1, status.TotalUsersCached);
            Assert.Equal(1, status.Users[0].MoodCacheEntries);
            Assert.Equal(1, status.Users[0].LocalPickCount);

            // Expired mood cache entry is pruned after TTL
            Assert.Null(reloaded.GetMoodCached(userId, moodKey, TimeSpan.FromHours(24), now.AddHours(25)));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void AdaptiveRefreshGate_SkipsExcludedUnusedAndDormantUsers()
    {
        var gate = ActivityAdaptiveRefreshGate.Default;
        var now = new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero);

        Assert.Equal(AdaptiveRefreshDecisionKind.SkipExcludedAccount,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "e2e-test-user", LastActivityDaysAgo = 0, LastFeatureAccessDaysAgo = 0, NowUtc = now }).Decision);
        Assert.Equal(AdaptiveRefreshDecisionKind.SkipExcludedAccount,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "hidden", IsHidden = true, LastActivityDaysAgo = 0, LastFeatureAccessDaysAgo = 0, NowUtc = now }).Decision);
        Assert.Equal(AdaptiveRefreshDecisionKind.SkipExcludedAccount,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "disabled", IsDisabled = true, LastActivityDaysAgo = 0, LastFeatureAccessDaysAgo = 0, NowUtc = now }).Decision);

        Assert.Equal(AdaptiveRefreshDecisionKind.SkipUnusedFeature,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "alice", LastActivityDaysAgo = 1, LastFeatureAccessDaysAgo = 46, NowUtc = now }).Decision);

        Assert.Equal(AdaptiveRefreshDecisionKind.SkipDormantPaused,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "bob", LastActivityDaysAgo = 35, LastFeatureAccessDaysAgo = 5, HasCache = true, CacheAgeHours = 900, NowUtc = now }).Decision);

        Assert.Equal(AdaptiveRefreshDecisionKind.SkipUnchangedDelta,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "carol", LastActivityDaysAgo = 1, LastFeatureAccessDaysAgo = 1, HasCache = true, CacheAgeHours = 48, WatchedItemsDelta = 0, DismissalsDelta = 0, ProfileHashChanged = false, NowUtc = now }).Decision);

        Assert.Equal(AdaptiveRefreshDecisionKind.Refresh,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "carol", LastActivityDaysAgo = 1, LastFeatureAccessDaysAgo = 1, HasCache = true, CacheAgeHours = 26, WatchedItemsDelta = 1, NowUtc = now }).Decision);

        Assert.Equal(AdaptiveActivityTier.Moderate,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "dave", LastActivityDaysAgo = 7, LastFeatureAccessDaysAgo = 7, HasCache = true, CacheAgeHours = 48, WatchedItemsDelta = 1, NowUtc = now }).Tier);

        Assert.Equal(AdaptiveActivityTier.Low,
            gate.Evaluate(new AdaptiveRefreshInput { Username = "eve", LastActivityDaysAgo = 20, LastFeatureAccessDaysAgo = 20, HasCache = true, CacheAgeHours = 100, WatchedItemsDelta = 1, NowUtc = now }).Tier);
    }

    [Fact]
    public void BuildProfile_ExcludesSeason0Specials_AndDetectsContinuingCatchUpAfterHiatus()
    {
        var seriesId = Guid.NewGuid();
        var libFolder = new CollectionFolder { Id = Guid.NewGuid(), Name = "Serien", CollectionType = CollectionType.tvshows };
        var series = new Series
        {
            Id = seriesId,
            Name = "Starlight Odyssey",
            ProductionYear = 2023,
            Genres = new[] { "Sci-Fi", "Drama" },
            CommunityRating = 8.4f,
            ProviderIds = new Dictionary<string, string> { ["Tmdb"] = "99901" }
        };

        var episodes = new List<BaseItem>();
        var userData = new Dictionary<Guid, UserItemData>();
        var nowUtc = DateTime.UtcNow;

        // 4 played regular episodes (last watched 50 days ago = >45d hiatus!)
        for (var i = 1; i <= 4; i++)
        {
            var ep = new Episode { Id = Guid.NewGuid(), SeriesId = seriesId, ParentIndexNumber = 1, IndexNumber = i, Name = $"Ep {i}", DateCreated = nowUtc.AddDays(-90) };
            episodes.Add(ep);
            userData[ep.Id] = new UserItemData { Key = ep.Id.ToString("N"), Played = true, PlayCount = i == 1 ? 2 : 1, LastPlayedDate = nowUtc.AddDays(-50) };
        }

        // 1 unplayed new regular episode (S02E01, added 5 days ago) -> should be catch-up!
        var nextEp = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 2,
            IndexNumber = 1,
            Name = "The Return",
            RunTimeTicks = TimeSpan.FromMinutes(42).Ticks,
            DateCreated = nowUtc.AddDays(-5)
        };
        episodes.Add(nextEp);

        // 1 unplayed Season 0 special added 1 day ago -> MUST be excluded from counts & catch-up!
        var specialEp = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 0,
            IndexNumber = 1,
            Name = "Behind the Scenes",
            DateCreated = nowUtc.AddDays(-1)
        };
        episodes.Add(specialEp);

        var (user, userMgr, libMgr, dataMgr) = CreateMockJellyfinWorld(libFolder, new List<BaseItem> { series }, episodes, userData);
        var svc = new UserTasteProfileService(userMgr.Object, libMgr.Object, dataMgr.Object, NullLogger<UserTasteProfileService>.Instance);

        var config = new PluginConfiguration { RecommendationIncludedLibraries = "Serien", RecommendationDedupLibraries = string.Empty };
        var profile = svc.BuildProfile(user.Id, null, config);

        // 5 regular episodes (4 played + 1 new S02E01); S00 special MUST NOT be counted!
        Assert.Equal(5, profile.SeriesEpisodeCounts[seriesId]);
        Assert.Equal(4, profile.WatchedItemsCount);
        Assert.Single(profile.CatchUpNewEpisodes);
        Assert.Equal("S02E01", profile.CatchUpNewEpisodes[0].NextEpisodeLabel);
        Assert.Equal("The Return", profile.CatchUpNewEpisodes[0].NextEpisodeTitle);
        Assert.Equal(42, profile.CatchUpNewEpisodes[0].RuntimeMinutes);
        Assert.Equal(1, profile.CatchUpNewEpisodes[0].NewEpisodeCount);
        Assert.Equal(60, profile.CatchUpNewEpisodes[0].WindowDays); // extended window due to rewatch (playCount == 2)
    }

    [Fact]
    public async Task GenerateEveningFeedAsync_UsesWarmCacheZeroAiCalls_LiveMergesCatchUp_AndFiltersPresets()
    {
        var tempCache = Path.Combine(Path.GetTempPath(), $"evening_cache_{Guid.NewGuid():N}.json");
        var tempDismiss = Path.Combine(Path.GetTempPath(), $"evening_dismiss_{Guid.NewGuid():N}.json");
        try
        {
            var seriesId = Guid.NewGuid();
            var libFolder = new CollectionFolder { Id = Guid.NewGuid(), Name = "Anime", CollectionType = CollectionType.tvshows };
            var series = new Series { Id = seriesId, Name = "Nova Blade", Path = "/media/Anime/Nova Blade", ProductionYear = 2024, Genres = new[] { "Animation", "Action" }, Tags = new[] { "anime" }, CommunityRating = 8.6f };
            var nowUtc = DateTime.UtcNow;
            var episodes = new List<BaseItem>();
            var userData = new Dictionary<Guid, UserItemData>();
            for (var i = 1; i <= 4; i++)
            {
                var ep = new Episode { Id = Guid.NewGuid(), SeriesId = seriesId, ParentIndexNumber = 1, IndexNumber = i, Name = $"Ep {i}", DateCreated = nowUtc.AddDays(-60) };
                episodes.Add(ep);
                userData[ep.Id] = new UserItemData { Key = ep.Id.ToString("N"), Played = true, PlayCount = 1, LastPlayedDate = nowUtc.AddDays(-20) };
            }

            episodes.Add(new Episode
            {
                Id = Guid.NewGuid(),
                SeriesId = seriesId,
                ParentIndexNumber = 1,
                IndexNumber = 5,
                Name = "Awakening",
                RunTimeTicks = TimeSpan.FromMinutes(24).Ticks,
                DateCreated = nowUtc.AddDays(-2)
            });

            var (user, userMgr, libMgr, dataMgr) = CreateMockJellyfinWorld(libFolder, new List<BaseItem> { series }, episodes, userData);
            var tasteSvc = new UserTasteProfileService(userMgr.Object, libMgr.Object, dataMgr.Object, NullLogger<UserTasteProfileService>.Instance);
            var cacheStore = new RecommendationCacheStore(tempCache);
            var dismissStore = new RecommendationDismissalStore(tempDismiss);
            dismissStore.AddDismissal(user.Id, "Dismissed Show", "not_interested");

            cacheStore.SaveEveningFeed(user.Id, user.Username, new EveningFeedResponse
            {
                UserId = user.Id,
                Username = user.Username,
                ModelUsed = "auto/smart",
                LocalLibraryPicks = new List<RecommendationItem>
                {
                    new() { Title = "Dismissed Show", MediaType = "series", Rating = 8.0 },
                    new() { Title = "Quick Anime Gem", MediaType = "series", IsAnime = true, RuntimeMinutes = 22, Rating = 8.5, Genres = new List<string> { "Animation" } },
                    new() { Title = "Epic Movie", MediaType = "movie", Rating = 8.1, VoteCount = 500, Genres = new List<string> { "Sci-Fi" } }
                },
                SeerrDiscoveryPicks = new List<RecommendationItem>
                {
                    new() { Title = "Hidden Gem Film", MediaType = "movie", Rating = 8.3, VoteCount = 800, Genres = new List<string> { "Drama" } }
                }
            }, "hash", 4, 0, "Active", aiCalled: true);

            var handler = new CountingHttpHandler();
            using var httpClient = new HttpClient(handler);
            var factory = new SingleClientFactory(httpClient);
            var chatClient = new OmniRouteChatClient(httpClient, NullLogger<OmniRouteChatClient>.Instance);
            var seerr = new SeerrBridgeService(httpClient, NullLogger<SeerrBridgeService>.Instance);
            var reqSvc = new StreamRequestService(new Mock<IAnimeSyncService>().Object, seerr, NullLogger<StreamRequestService>.Instance);
            var recSvc = new AiRecommendationService(tasteSvc, dismissStore, chatClient, seerr, reqSvc, factory, NullLogger<AiRecommendationService>.Instance, cacheStore);

            var config = new PluginConfiguration { EnableAiRecommendations = true, RecommendationIncludedLibraries = "Anime", RecommendationDedupLibraries = string.Empty };
            var feed = await recSvc.GenerateEveningFeedAsync(new EveningFeedRequest
            {
                UserId = user.Id,
                Preset = "quick_anime",
                UseCache = true,
                IncludeCatchUpNewEpisodes = true,
                Surface = "launcher_quick_picker"
            }, config, TestContext.Current.CancellationToken);

            Assert.True(feed.CacheHit);
            Assert.Equal(0, handler.RequestCount); // 0 live AI tokens!
            Assert.Single(feed.LocalLibraryPicks);
            Assert.Equal("Quick Anime Gem", feed.LocalLibraryPicks[0].Title);
            Assert.Empty(feed.SeerrDiscoveryPicks);
            Assert.Single(feed.CatchUpNewEpisodes);
            Assert.Equal("S01E05", feed.CatchUpNewEpisodes[0].NextEpisodeLabel);
            Assert.NotNull(cacheStore.GetUserEntry(user.Id)?.LastAccessedBySurfaceUtc["launcher_quick_picker"]);
        }
        finally
        {
            if (File.Exists(tempCache)) File.Delete(tempCache);
            if (File.Exists(tempDismiss)) File.Delete(tempDismiss);
        }
    }

    [Fact]
    public void OmniRouteExtract_UsesLlmJsonExtractor_AndFiltersHonorRequestOverrides()
    {
        var raw = "{\"choices\":[{\"message\":{\"content\":\"<think>reasoning</think>```json\\n[{\\\"title\\\":\\\"Arrival\\\"}]\\n```\"}}]}";
        Assert.Equal("[{\"title\":\"Arrival\"}]", OmniRouteChatClient.ExtractAssistantContent(raw));

        var item = new RecommendationItem { Title = "Some Show", MediaType = "series", Genres = new List<string> { "Horror" }, OriginalLanguage = "fr", Rating = 8.0, Year = 2024 };
        var cfg = new PluginConfiguration();
        Assert.False(AiRecommendationService.PassesFilters(item, new RecommendationRequest { ExcludedGenres = "Horror" }, cfg));
        Assert.False(AiRecommendationService.PassesFilters(item, new RecommendationRequest { ExcludedLanguages = "fr" }, cfg));
        Assert.True(AiRecommendationService.PassesFilters(item, new RecommendationRequest(), cfg));

        Assert.Equal(LibraryWeightMode.Excluded, ProportionalLibraryWeighter.ClassifyLibrary("YouTube", "tvshows"));
        Assert.Equal(LibraryWeightMode.Excluded, ProportionalLibraryWeighter.ClassifyLibrary("Books", "books"));
        Assert.Equal(LibraryWeightMode.DedupOnly, ProportionalLibraryWeighter.ClassifyLibrary("Movies (Emby)", "movies"));
        Assert.Equal(LibraryWeightMode.Primary, ProportionalLibraryWeighter.ClassifyLibrary("Movies", "movies"));
    }
}
