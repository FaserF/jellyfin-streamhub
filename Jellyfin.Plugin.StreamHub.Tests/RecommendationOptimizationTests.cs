using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class RecommendationOptimizationTests
{
    private static (User User, Mock<IUserManager> Users, Mock<ILibraryManager> Libs, Mock<IUserDataManager> Data) CreateMockWorld(
        CollectionFolder libFolder,
        List<BaseItem> topItems,
        List<BaseItem> episodes,
        Dictionary<Guid, UserItemData> userData)
    {
        var user = new User("fabian", "default", "default");
        var rootFolder = new Mock<Folder>();
        rootFolder.Setup(r => r.GetChildren(It.IsAny<User>(), It.IsAny<bool>()))
            .Returns(new List<BaseItem> { libFolder });

        var userMgr = new Mock<IUserManager>();
        userMgr.Setup(m => m.GetUserById(user.Id)).Returns(user);
        userMgr.Setup(m => m.GetUsers()).Returns(new[] { user });

        var libMgr = new Mock<ILibraryManager>();
        libMgr.Setup(m => m.GetUserRootFolder()).Returns(rootFolder.Object);
        libMgr.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns((InternalItemsQuery q) => q.IncludeItemTypes.Contains(BaseItemKind.Episode) ? episodes : topItems);

        var dataMgr = new Mock<IUserDataManager>();
        dataMgr.Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
            .Returns((User _, BaseItem item) => userData.TryGetValue(item.Id, out var ud) ? ud : new UserItemData { Key = item.Id.ToString("N") });

        return (user, userMgr, libMgr, dataMgr);
    }

    [Fact]
    public void PreferencesStore_DefaultsOptInOff_PersistsAndClampsThreshold()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rec_prefs_{Guid.NewGuid():N}.json");
        try
        {
            var userId = Guid.NewGuid();
            var otherUserId = Guid.NewGuid();
            var store = new RecommendationPreferencesStore(tempPath);

            var def = store.GetPreferences(userId);
            Assert.False(def.PreferLongerSeries);
            Assert.Equal(13, def.PreferredMinEpisodes);

            var saved = store.SetPreferences(userId, preferLongerSeries: true, preferredMinEpisodes: 13);
            Assert.True(saved.PreferLongerSeries);
            Assert.Equal(13, saved.PreferredMinEpisodes);

            var clamped = store.SetPreferences(otherUserId, preferLongerSeries: true, preferredMinEpisodes: 999);
            Assert.Equal(200, clamped.PreferredMinEpisodes);

            // Reload from disk to verify persistence.
            var reloaded = new RecommendationPreferencesStore(tempPath);
            var loaded = reloaded.GetPreferences(userId);
            Assert.True(loaded.PreferLongerSeries);
            Assert.Equal(13, loaded.PreferredMinEpisodes);
            Assert.Equal(2, reloaded.GetAllPreferences().Count);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void CacheStore_InvalidateUser_RemovesOnlyTargetUser()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rec_cache_inv_{Guid.NewGuid():N}.json");
        try
        {
            var u1 = Guid.NewGuid();
            var u2 = Guid.NewGuid();
            var store = new RecommendationCacheStore(tempPath);
            store.RecordFeatureAccess(u1, "launcher_home");
            store.RecordFeatureAccess(u2, "launcher_home");

            Assert.True(store.InvalidateUser(u1));
            Assert.Null(store.GetUserEntry(u1));
            Assert.NotNull(store.GetUserEntry(u2));
            Assert.False(store.InvalidateUser(u1));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void LongSeriesPreferenceBoost_AppliesSoftBoostOnlyWhenOptedIn()
    {
        var optedIn = new UserRecommendationPreferences { PreferLongerSeries = true, PreferredMinEpisodes = 13 };
        var optedOut = new UserRecommendationPreferences { PreferLongerSeries = false, PreferredMinEpisodes = 13 };

        Assert.Equal(10.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("series", 24, optedIn));
        Assert.Equal(10.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("tv", 14, optedIn));
        // <= 13 episodes receives 0 (not excluded).
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("series", 13, optedIn));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("series", 12, optedIn));
        // Disabled or movie always receives 0.
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("series", 24, optedOut));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("series", 24, null));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeLongSeriesPreferenceBoost("movie", 24, optedIn));
    }

    [Fact]
    public void EraDistancePenalty_PenalizesOldErasAndUnverifiedFutureReleases()
    {
        var profile = new UserTasteProfile { P25Year = 2018, MedianPreferredYear = 2022, P75Year = 2025 };

        // softFloor = max(1995, 2018 - 5) = 2013
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(2022, 500, profile, currentYearUtc: 2027));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(2013, 500, profile, currentYearUtc: 2027));
        Assert.Equal(-18.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(1989, 5000, profile, currentYearUtc: 2027));
        Assert.Equal(-18.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(1978, 500, profile, currentYearUtc: 2027));
        Assert.Equal(-5.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(2008, 500, profile, currentYearUtc: 2027));
        // Unverified future release vs established future release
        Assert.Equal(-10.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(2028, 10, profile, currentYearUtc: 2027));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeEraDistancePenalty(2028, 120, profile, currentYearUtc: 2027));
    }

    [Fact]
    public void UnwatchedSequelPenalty_PenalizesUnownedPart2MovieOnly()
    {
        var profile = new UserTasteProfile();
        profile.OwnedFranchiseKeys.Add(FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeFranchiseKey("Harry Potter and the Deathly Hallows: Part 1"));
        profile.OwnedFranchiseKeys.Add(FaserF.Jellyfin.Common.Recommendations.RecommendationGenreHelpers.NormalizeFranchiseKey("Iron Man"));

        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Pretty Guardian Sailor Moon Eternal Part 2", "movie", profile));
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Dune Chapter 2", "movie", profile));
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Dune: Part Two", "movie", profile));
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Terminator 2: Judgment Day", "movie", profile));
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("John Wick 3 - Parabellum", "movie", profile));
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Rocky III", "movie", profile));
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Kill Bill: Vol. 2", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Iron Man 2", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Harry Potter and the Deathly Hallows: Part 2", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Attack on Titan Part 2", "series", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Big Hero 6", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("District 9", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Blade Runner 2049", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("12 Angry Men", "movie", profile));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Upgrade", "movie", profile));
    }

    [Fact]
    public void UnwatchedSequelPenalty_PenalizesUnownedIronMan2()
    {
        var profile = new UserTasteProfile();
        Assert.Equal(-12.0, RecommendationScoreAdjuster.ComputeUnwatchedSequelPenalty("Iron Man 2", "movie", profile));
    }

    [Fact]
    public void MovieRatingAndSeedBoost_BalancesQualityAgainstSingleSeed()
    {
        var darkestAdj = RecommendationScoreAdjuster.ComputeMovieRatingQualityAdjustment("movie", 7.01, 2800);
        var upgradeAdj = RecommendationScoreAdjuster.ComputeMovieRatingQualityAdjustment("movie", 7.51, 4500);
        Assert.True(darkestAdj < -1.5 && darkestAdj > -2.5, $"Expected ~-1.9, got {darkestAdj}");
        Assert.True(upgradeAdj > 1.0 && upgradeAdj < 1.5, $"Expected ~+1.26, got {upgradeAdj}");
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeMovieRatingQualityAdjustment("series", 6.5, 1000));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeMovieRatingQualityAdjustment("movie", 7.35, 500));
        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeMovieRatingQualityAdjustment("movie", 8.0, 50));

        Assert.Equal(0.0, RecommendationScoreAdjuster.ComputeSeedBoost(false, 0));
        Assert.Equal(8.0, RecommendationScoreAdjuster.ComputeSeedBoost(true, 1));
        Assert.Equal(11.0, RecommendationScoreAdjuster.ComputeSeedBoost(true, 2));
        Assert.Equal(14.0, RecommendationScoreAdjuster.ComputeSeedBoost(true, 3));
        Assert.Equal(14.0, RecommendationScoreAdjuster.ComputeSeedBoost(true, 5));
        Assert.Equal(5.0, RecommendationScoreAdjuster.ComputeSeedBoost(false, 1));
        Assert.Equal(7.0, RecommendationScoreAdjuster.ComputeSeedBoost(false, 2));
        Assert.Equal(9.0, RecommendationScoreAdjuster.ComputeSeedBoost(false, 3));
    }

    [Fact]
    public void TryInferItemLanguage_NormalizesMetadataAndTagsWithoutDb()
    {
        var jpnItem = new Series { Id = Guid.NewGuid(), Name = "Show A", PreferredMetadataLanguage = "jpn" };
        var tagItem = new Series { Id = Guid.NewGuid(), Name = "Show B", Tags = new[] { "drama", "lang:ger" } };
        var noneItem = new Series { Id = Guid.NewGuid(), Name = "Show C" };

        Assert.Equal("ja", UserTasteProfileService.TryInferItemLanguage(jpnItem));
        Assert.Equal("de", UserTasteProfileService.TryInferItemLanguage(tagItem));
        Assert.Null(UserTasteProfileService.TryInferItemLanguage(noneItem));
    }

    [Fact]
    public void InterleaveAnimeAndLiveAction_PreventsAnimeClustering()
    {
        var items = new List<RecommendationItem>
        {
            new() { Title = "A1", IsAnime = true },
            new() { Title = "A2", IsAnime = true },
            new() { Title = "A3", IsAnime = true },
            new() { Title = "A4", IsAnime = true },
            new() { Title = "L1", IsAnime = false },
            new() { Title = "L2", IsAnime = false },
            new() { Title = "L3", IsAnime = false },
            new() { Title = "L4", IsAnime = false }
        };

        var interleaved = RecommendationScoreAdjuster.InterleaveAnimeAndLiveAction(items, animePct: 50);

        Assert.Equal(8, interleaved.Count);
        Assert.Equal("A1", interleaved[0].Title);
        Assert.Equal("L1", interleaved[1].Title);
        Assert.Equal("A2", interleaved[2].Title);
        Assert.Equal("L2", interleaved[3].Title);
    }

    [Fact]
    public void ScoreLocalCandidate_LongerSeriesOutranksShorterWhenOptedIn_AndGuardsUnverifiedTen()
    {
        var profile = new UserTasteProfile { P25Year = 2018, MedianPreferredYear = 2022, P75Year = 2025 };
        profile.GenreWeights["Action"] = 10.0;
        var prefs = new UserRecommendationPreferences { PreferLongerSeries = true, PreferredMinEpisodes = 13 };

        var longShow = new LocalMediaCandidate
        {
            ItemId = Guid.NewGuid(), Title = "Long Gem", MediaType = "tv", Year = 2022,
            CommunityRating = 8.4f, VoteCount = 500, EpisodeCount = 24, TmdbId = 1001,
            Genres = new List<string> { "Action" }, Overview = "Great show"
        };
        var shortShow = new LocalMediaCandidate
        {
            ItemId = Guid.NewGuid(), Title = "Short Gem", MediaType = "tv", Year = 2022,
            CommunityRating = 8.4f, VoteCount = 500, EpisodeCount = 12, TmdbId = 1002,
            Genres = new List<string> { "Action" }, Overview = "Great show"
        };
        var unverifiedTen = new LocalMediaCandidate
        {
            ItemId = Guid.NewGuid(), Title = "Phantom 2028", MediaType = "tv", Year = DateTime.UtcNow.Year + 1,
            CommunityRating = 10.0f, VoteCount = 0, EpisodeCount = 12, TmdbId = 1003,
            Genres = new List<string> { "Action" }, Overview = "Upcoming"
        };

        var longScore = AiRecommendationService.ScoreLocalCandidate(longShow, profile, 6, true, prefs);
        var shortScore = AiRecommendationService.ScoreLocalCandidate(shortShow, profile, 6, true, prefs);
        var phantomScore = AiRecommendationService.ScoreLocalCandidate(unverifiedTen, profile, 6, true, prefs);

        Assert.True(longScore > shortScore + 8.0, $"Expected longScore ({longScore}) to significantly beat shortScore ({shortScore})");
        Assert.True(shortScore > phantomScore, $"Expected verified shortScore ({shortScore}) to beat unverified future phantomScore ({phantomScore})");
    }

    [Fact]
    public void UserTasteProfileService_TreatsMoreThanOneEpisodeAsStarted()
    {
        var libFolder = new CollectionFolder { Id = Guid.NewGuid(), Name = "Serien", CollectionType = CollectionType.tvshows };
        var oneEpId = Guid.NewGuid();
        var twoEpId = Guid.NewGuid();
        var oneEpSeries = new Series { Id = oneEpId, Name = "Pilot Only Show", Path = "/data/tv/Pilot Only Show", ProductionYear = 2024, Genres = new[] { "Action" } };
        var twoEpSeries = new Series { Id = twoEpId, Name = "Started Show", Path = "/data/tv/Started Show", ProductionYear = 2024, Genres = new[] { "Action" } };

        var episodes = new List<BaseItem>();
        var userData = new Dictionary<Guid, UserItemData>();
        var nowUtc = DateTime.UtcNow;

        for (var i = 1; i <= 12; i++)
        {
            var e1 = new Episode { Id = Guid.NewGuid(), SeriesId = oneEpId, ParentIndexNumber = 1, IndexNumber = i, Name = $"E{i}" };
            episodes.Add(e1);
            if (i == 1)
            {
                userData[e1.Id] = new UserItemData { Key = e1.Id.ToString("N"), Played = true, PlayCount = 1, LastPlayedDate = nowUtc.AddDays(-10) };
            }

            var e2 = new Episode { Id = Guid.NewGuid(), SeriesId = twoEpId, ParentIndexNumber = 1, IndexNumber = i, Name = $"E{i}" };
            episodes.Add(e2);
            if (i <= 2)
            {
                userData[e2.Id] = new UserItemData { Key = e2.Id.ToString("N"), Played = true, PlayCount = 1, LastPlayedDate = nowUtc.AddDays(-10) };
            }
        }

        var (user, userMgr, libMgr, dataMgr) = CreateMockWorld(libFolder, new List<BaseItem> { oneEpSeries, twoEpSeries }, episodes, userData);
        var svc = new UserTasteProfileService(userMgr.Object, libMgr.Object, dataMgr.Object, NullLogger<UserTasteProfileService>.Instance);
        var cfg = new PluginConfiguration { RecommendationIncludedLibraries = "Serien", RecommendationLocalIncludedLibraries = "Serien", RecommendationDedupLibraries = string.Empty };

        var profile = svc.BuildProfile(user.Id, null, cfg);
        Assert.DoesNotContain(oneEpId, profile.StartedSeriesIds);
        Assert.Contains(twoEpId, profile.StartedSeriesIds);

        var unwatched = svc.GetUnwatchedLocalCandidates(
            user.Id, null, null, "series", cfg,
            profile.StartedSeriesIds, profile.SeriesEpisodeCounts, excludeInProgress: true);
        Assert.Contains(unwatched, c => c.ItemId == oneEpId);
        Assert.DoesNotContain(unwatched, c => c.ItemId == twoEpId);
    }

    [Fact]
    public void SyncExclusionReader_ParsesEmbyConsumetNewsletter_AndHonorsOptOut()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"sync_excl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var embyXml = """
                <?xml version="1.0" encoding="utf-8"?>
                <PluginConfiguration>
                  <ExcludedTmdbIds>820067,1153706</ExcludedTmdbIds>
                  <ExcludedSeriesTitles>Golden Girls;Soul Eater</ExcludedSeriesTitles>
                  <ExcludedMovieTitles>Kiss x Sis;Detroit Metal City</ExcludedMovieTitles>
                </PluginConfiguration>
                """;
            File.WriteAllText(Path.Combine(tempDir, "Jellyfin.Plugin.Emby.xml"), embyXml, Encoding.UTF8);

            var reader = new SyncExclusionReader(tempDir);
            var cfg = new PluginConfiguration
            {
                RecommendationExcludeSyncExclusions = true,
                ConsumetExcludedShows = "elf-17,mad-bull-34",
                NewsletterExcludedTitles = "Boring Documentary, Hidden Test"
            };

            var ex = reader.ReadExclusions(cfg);
            Assert.True(ex.IsExcluded("Soul Eater", null));
            Assert.True(ex.IsExcluded("Detroit Metal City", null));
            Assert.True(ex.IsExcluded("Any Alias", 820067));
            Assert.True(ex.IsExcluded("Elf 17", null));
            Assert.True(ex.IsExcluded("Boring Documentary", null));
            Assert.False(ex.IsExcluded("Vinland Saga", 88803));

            cfg.RecommendationExcludeSyncExclusions = false;
            var empty = reader.ReadExclusions(cfg);
            Assert.False(empty.IsExcluded("Soul Eater", 820067));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DynamicAnimeRatio_StrictlyProportional_AndZeroHardExcludesAnime()
    {
        var cfg = new PluginConfiguration { RecommendationAnimeRatioPct = -1, RecommendationSeriesRatioPct = -1 };
        var req = new RecommendationRequest { MediaType = "mix_all" };

        var zeroProfile = new UserTasteProfile { AnimeAffinityRatio = 0.0, SeriesAffinityRatio = 0.8 };
        var (_, zeroPct) = AiRecommendationService.ResolveEffectiveRatios(req, zeroProfile, cfg);
        Assert.Equal(0, zeroPct);

        var mixedPool = new List<RecommendationItem>
        {
            new() { Title = "Anime A", MediaType = "series", IsAnime = true, Rating = 9.0, VoteCount = 500 },
            new() { Title = "Anime B", MediaType = "series", IsAnime = true, Rating = 8.9, VoteCount = 500 },
            new() { Title = "Live A", MediaType = "series", IsAnime = false, Rating = 7.8, VoteCount = 500 }
        };
        var zeroPicked = AiRecommendationService.SelectWithRatios(mixedPool, req, zeroProfile, cfg, 3);
        Assert.All(zeroPicked, i => Assert.False(i.IsAnime));

        var heavyProfile = new UserTasteProfile { AnimeAffinityRatio = 0.80, SeriesAffinityRatio = 0.90 };
        var (_, heavyPct) = AiRecommendationService.ResolveEffectiveRatios(req, heavyProfile, cfg);
        Assert.Equal(80, heavyPct);

        var veryHeavyProfile = new UserTasteProfile { AnimeAffinityRatio = 0.90, SeriesAffinityRatio = 0.90 };
        var (_, veryHeavyPct) = AiRecommendationService.ResolveEffectiveRatios(req, veryHeavyProfile, cfg);
        Assert.Equal(90, veryHeavyPct);
    }

    [Fact]
    public void IsLikelyAnimeItem_DetectsJapaneseLanguageAndAnimeTags()
    {
        var jaShow = new Series { Id = Guid.NewGuid(), Name = "Dr. STONE", PreferredMetadataLanguage = "ja", Genres = new[] { "Action", "Adventure" } };
        var taggedShow = new Series { Id = Guid.NewGuid(), Name = "Tagged Shonen", Genres = Array.Empty<string>(), Tags = new[] { "shounen" } };
        var liveShow = new Series { Id = Guid.NewGuid(), Name = "The Mentalist", PreferredMetadataLanguage = "en", Genres = new[] { "Crime", "Drama" } };

        Assert.True(UserTasteProfileService.IsLikelyAnimeItem(jaShow, jaShow.Genres, Array.Empty<string>()));
        Assert.True(UserTasteProfileService.IsLikelyAnimeItem(taggedShow, Array.Empty<string>(), taggedShow.Tags));
        Assert.False(UserTasteProfileService.IsLikelyAnimeItem(liveShow, liveShow.Genres, Array.Empty<string>()));
    }

    private sealed class MockSeerrHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.PathAndQuery ?? string.Empty;
            string json = path switch
            {
                var p when p.Contains("/api/v1/search?query=Wistoria", StringComparison.OrdinalIgnoreCase) =>
                    "{\"results\":[{\"id\":245842,\"mediaType\":\"tv\",\"name\":\"Wistoria: Wand and Sword\",\"voteAverage\":8.0,\"voteCount\":180,\"genreIds\":[16,10759,10765],\"originalLanguage\":\"ja\"}]}",
                var p when p.Contains("/api/v1/tv/245842/recommendations", StringComparison.OrdinalIgnoreCase) =>
                    "{\"results\":[{\"id\":999001,\"mediaType\":\"tv\",\"name\":\"Seeded Fantasy Gem\",\"firstAirDate\":\"2024-01-01\",\"voteAverage\":8.4,\"voteCount\":400,\"genreIds\":[16,10759,10765],\"originalLanguage\":\"ja\"}]}",
                _ => "{\"results\":[]}"
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class StaticClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    [Fact]
    public async Task SeerrDiscoveryScorer_UsesAlreadySeenAsPositiveSeed_WhileExcludingIt()
    {
        using var client = new HttpClient(new MockSeerrHandler());
        var factory = new StaticClientFactory(client);
        var bridge = new SeerrBridgeService(client, NullLogger<SeerrBridgeService>.Instance);
        var scorer = new SeerrDiscoveryScorer(bridge, factory, NullLogger<SeerrDiscoveryScorer>.Instance);
        var cfg = new PluginConfiguration { SeerrUrl = "http://seerr.local", SeerrApiKey = "test", RecommendationIncludeTmdbSimilar = true };
        var profile = new UserTasteProfile { P25Year = 2018, MedianPreferredYear = 2022, P75Year = 2025, AnimeAffinityRatio = 0.8 };
        profile.GenreWeights["Action"] = 10;
        var dismissed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wistoriawandandsword", "wistoria: wand and sword" };

        var results = await scorer.FetchCandidatesAsync(
            profile, "mix_all", includeMovies: false, includeSeries: true, cfg,
            TestContext.Current.CancellationToken,
            dismissedSet: dismissed,
            effectiveAnimePct: 80,
            alreadySeenTitles: new[] { "Wistoria: Wand and Sword" });

        Assert.Contains(results, r => r.Item.Title == "Seeded Fantasy Gem" && r.FromSeedRecommendation);
        Assert.DoesNotContain(results, r => r.Item.Title.Contains("Wistoria", StringComparison.OrdinalIgnoreCase));
    }
}
