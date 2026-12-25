using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class RecommendationServiceTests
{
    [Fact]
    public void BuildPrompts_IncludesHitsDropsAndExclusions()
    {
        var profile = new UserTasteProfile
        {
            UserId = Guid.NewGuid(),
            Username = "Fabian",
            AnalyzedLibraries = new List<string> { "Serien", "Filme" },
            CompletedHits = new List<string> { "Overlord (2015) [x5]", "Frieren (2023)" },
            InProgressTitles = new List<string> { "Black Clover (2017) [136/185 Ep.]" },
            RecentActivity = new List<string> { "Your Name. (2016)" },
            DroppedEarly = new List<string> { "Tower of God (2020)" },
            AllOwnedTitles = new List<string> { "Overlord", "Frieren", "Solo Leveling" },
            PriorityOwnedExclusions = new List<string> { "Overlord", "Frieren", "Solo Leveling" },
            GenreWeights = new Dictionary<string, double> { ["Fantasy"] = 12.0, ["Action"] = 9.5 },
            AnimeAffinityRatio = 0.65
        };

        var dismissed = new List<DismissedTitleEntry>
        {
            new() { Title = "Code Geass", Reason = "not_interested" },
            new() { Title = "Demon Slayer", Reason = "already_seen" }
        };

        var trending = new List<string> { "Solo Leveling Season 2", "Dandadan" };
        var rejected = new List<string> { "Attack on Titan (already owned/watched/dismissed)" };

        var (systemPrompt, userPrompt) = AiRecommendationService.BuildPrompts(
            profile,
            dismissed,
            trending,
            count: 6,
            mediaType: "anime_series",
            minEpisodes: 24,
            audioPref: "en_dub",
            moodPrompt: "Epic Fantasy",
            minYear: 0,
            movieQuota: null,
            seriesQuota: null,
            rejectedFeedback: rejected);

        // Wait for consistent quota math in BuildPrompts
        var (sysQ, usrQ) = AiRecommendationService.BuildPrompts(
            profile,
            dismissed,
            trending,
            count: 16,
            mediaType: "mix_all",
            minEpisodes: 12,
            audioPref: "en_dub",
            moodPrompt: null,
            minYear: 0,
            movieQuota: 8,
            seriesQuota: 8);
        Assert.Contains("STRICT QUOTA: Return 8 movies", usrQ);
        Assert.Contains("and 8 series", usrQ);
        Assert.Contains("Return exactly 16 recommendations", usrQ);
        Assert.NotNull(sysQ);

        Assert.Contains("JSON array", systemPrompt);
        Assert.Contains("Return exactly 6 recommendations", userPrompt);
        Assert.Contains("24+ episodes", userPrompt);
        Assert.Contains("en_dub", userPrompt);
        Assert.Contains("Epic Fantasy", userPrompt);
        Assert.Contains("Dandadan", userPrompt);
        Assert.Contains("Overlord (2015) [x5]", userPrompt);
        Assert.Contains("Black Clover (2017)", userPrompt);
        Assert.Contains("Your Name. (2016)", userPrompt);
        Assert.Contains("Fantasy (12)", userPrompt);
        Assert.Contains("Tower of God (2020)", userPrompt);
        Assert.Contains("Code Geass (not_interested)", userPrompt);
        Assert.Contains("Solo Leveling", userPrompt);
        Assert.Contains("PREVIOUSLY REJECTED CANDIDATES", userPrompt);
        Assert.Contains("Attack on Titan", userPrompt);
    }

    [Fact]
    public void ParseRecommendations_HandlesMarkdownFences()
    {
        var raw = """
            ```json
            [
              {
                "title": "Vinland Saga",
                "year": 2019,
                "mediaType": "series",
                "episodeCount": 48,
                "audioInfo": "EN Dub available",
                "reason": "Epic worldbuilding and strong story from episode 1.",
                "genres": ["Action", "Adventure", "Drama"]
              }
            ]
            ```
            """;

        var items = AiRecommendationService.ParseRecommendations(raw);
        Assert.Single(items);
        Assert.Equal("Vinland Saga", items[0].Title);
        Assert.Equal(48, items[0].EpisodeCount);
        Assert.Equal("vinland-saga", items[0].Slug);
    }

    [Fact]
    public void ParseRecommendations_HandlesThinkBlocksObjectWrapperAndMalformedRow()
    {
        var raw = """
            <think>Let me analyze the user's watch history carefully...</think>
            ```json
            {
              "recommendations": [
                {
                  "title": "Link Click",
                  "year": 2021,
                  "mediaType": "series",
                  "episodeCount": 24,
                  "reason": "Time-travel mystery matching Steins;Gate.",
                  "genres": ["Mystery", "Drama"],
                },
                "invalid-string-entry",
                {
                  "title": "Suzume",
                  "year": 2022,
                  "mediaType": "movie",
                  "reason": "Shinkai visual storytelling.",
                }
              ]
            }
            ```
            """;

        var items = AiRecommendationService.ParseRecommendations(raw);
        Assert.Equal(2, items.Count);
        Assert.Equal("Link Click", items[0].Title);
        Assert.Equal("Suzume", items[1].Title);
        Assert.Equal("movie", items[1].MediaType);
    }

    [Fact]
    public void DismissalStore_PersistsDeduplicatesAndRemoves()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"animekai_dismissals_{Guid.NewGuid():N}.json");
        try
        {
            var userId = Guid.NewGuid();
            var store = new RecommendationDismissalStore(tempFile);
            store.AddDismissal(userId, "Code Geass", "not_interested");
            store.AddDismissal(userId, "code geass", "already_seen");
            store.AddDismissal(userId, "Demon Slayer", "already_seen");

            var reloaded = new RecommendationDismissalStore(tempFile);
            var list = reloaded.GetDismissed(userId);
            Assert.Equal(2, list.Count);

            Assert.True(reloaded.RemoveDismissal(userId, "Code Geass"));
            Assert.Single(reloaded.GetDismissed(userId));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void PassesFilters_EnforcesConstraintsAndNoiseGenres()
    {
        var config = new PluginConfiguration
        {
            RecommendationMinRating = 7.5,
            RecommendationMinVoteCount = 200,
            RecommendationMinYear = 2010,
            RecommendationMaxYear = 2025,
            RecommendationExcludedGenres = "Reality,Talk",
            RecommendationExcludedLanguages = "hi",
            RecommendationMaxRuntimeMinutes = 180
        };
        var req = new RecommendationRequest { UserId = Guid.NewGuid() };

        var passing = new RecommendationItem
        {
            Title = "Chernobyl",
            Year = 2019,
            Rating = 9.3,
            VoteCount = 5000,
            OriginalLanguage = "en",
            RuntimeMinutes = 60,
            Genres = new List<string> { "Drama", "History" }
        };
        Assert.True(AiRecommendationService.PassesFilters(passing, req, config));

        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "Bad Show", Year = 2020, Rating = 6.2, VoteCount = 500 }, req, config));
        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "Hindi Film", Year = 2020, Rating = 8.5, VoteCount = 500, OriginalLanguage = "hi" }, req, config));
        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "Talk Show", Year = 2020, Rating = 8.5, VoteCount = 500, Genres = new List<string> { "Talk" } }, req, config));
        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "The Colbert Report", Year = 2015, Rating = 8.0, VoteCount = 500, Genres = new List<string> { "News" } }, req, config));
        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "128", Year = 2023, Rating = 10.0, VoteCount = 500 }, req, config));
        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "Unknown Year Show", Year = null, Rating = 8.5, VoteCount = 500 }, req, config));
        Assert.False(AiRecommendationService.PassesFilters(new RecommendationItem { Title = "Mad Bull 34", Year = 1990, Rating = 8.5, VoteCount = 500 }, req, config));

        // Explicit mood prompt allows documentaries
        var docuReq = new RecommendationRequest { UserId = Guid.NewGuid(), MoodPrompt = "Spannende Doku über Technik" };
        var docuItem = new RecommendationItem { Title = "AlphaGo", Year = 2017, Rating = 8.0, VoteCount = 500, Genres = new List<string> { "Documentary" } };
        Assert.True(AiRecommendationService.PassesFilters(docuItem, docuReq, config));
    }

    [Fact]
    public void ScoreLocalCandidate_PrefersAcclaimedGenreMatchOverEmptyTenStarFluke()
    {
        var profile = new UserTasteProfile
        {
            AnimeAffinityRatio = 0.6,
            GenreWeights = new Dictionary<string, double>
            {
                ["Action"] = 10.0,
                ["Fantasy"] = 12.0,
                ["Mystery"] = 8.0,
                ["Crime"] = 7.0
            }
        };

        var fluke = new LocalMediaCandidate
        {
            Title = "Dug Dug",
            Year = 2026,
            MediaType = "movie",
            CommunityRating = 10.0,
            Genres = new List<string>(),
            Overview = string.Empty,
            TmdbId = null
        };

        var greatMatch = new LocalMediaCandidate
        {
            Title = "Tsukimichi -Moonlit Fantasy-",
            Year = 2021,
            MediaType = "tv",
            CommunityRating = 8.4,
            Genres = new List<string> { "Action", "Fantasy", "Adventure" },
            Overview = "A high school student is summoned to another world and builds a thriving realm.",
            TmdbId = 111819,
            EpisodeCount = 37,
            IsAnime = true,
            IsLocalLibrary = true
        };

        var flukeScore = AiRecommendationService.ScoreLocalCandidate(fluke, profile, 12);
        var matchScore = AiRecommendationService.ScoreLocalCandidate(greatMatch, profile, 12);
        Assert.True(matchScore > flukeScore, $"Expected {matchScore:F2} > {flukeScore:F2}");
    }

    [Fact]
    public void SelectFallbackItems_DropsUnverifiedConsumetSlugsAndZeroAffinityDiscover()
    {
        var config = new PluginConfiguration
        {
            RecommendationMinRating = 7.0,
            RecommendationMinVoteCount = 100
        };
        var req = new RecommendationRequest { UserId = Guid.NewGuid(), MediaType = "series", SeriesCount = 3 };

        var candidates = new List<ScoredDiscoveryCandidate>
        {
            new()
            {
                Item = new AnimeDiscoverItem("one-piece-1", "One Piece", null, null, null, null, "consumet", "one-piece-1"),
                Score = 50.0,
                IsAnime = true
            },
            new()
            {
                Item = new AnimeDiscoverItem("2734", "Law & Order: Special Victims Unit", "Crime procedural", null, 8.0, 1999, "seerr", "law-order-svu", "tv", 4452, "en", new[] { 80, 18 }),
                Score = 25.0,
                GenreAffinity = 0.0,
                IsAnime = false
            },
            new()
            {
                Item = new AnimeDiscoverItem("83095", "The Rising of the Shield Hero", "Isekai revenge story.", null, 8.4, 2019, "seerr", "shield-hero", "tv", 1620, "ja", new[] { 16, 10759, 10765 }),
                Score = 88.0,
                GenreAffinity = 0.9,
                IsAnime = true
            }
        };
        candidates[2].MatchedSeeds.Add("Re:ZERO");

        var picked = SeerrDiscoveryScorer.SelectFallbackItems(candidates, new HashSet<string>(), null, req, config, 0, 3, 3);
        Assert.Single(picked);
        Assert.Equal("The Rising of the Shield Hero", picked[0].Title);
    }

    [Fact]
    public void TasteProfileHelpers_MapsGenresAndNormalizesGermanLabels()
    {
        var mapped = TasteProfileHelpers.MapTmdbGenreIds(new[] { 16, 28, 80, 878, 10759, 10763, 10765 });
        Assert.Contains("Animation", mapped);
        Assert.Contains("Action", mapped);
        Assert.Contains("Crime", mapped);
        Assert.Contains("Science Fiction", mapped);
        Assert.Contains("Action & Adventure", mapped);
        Assert.Contains("News", mapped);
        Assert.Contains("Sci-Fi & Fantasy", mapped);

        var weights = new Dictionary<string, double> { ["Crime"] = 10.0, ["Science Fiction"] = 8.0, ["Fantasy"] = 12.0 };
        var affinity = TasteProfileHelpers.ComputeGenreAffinity(new[] { "Krimi", "Sci-Fi & Fantasy" }, weights);
        Assert.True(affinity >= 0.9);
        Assert.Equal("18 Presents", TasteProfileHelpers.CleanDisplayTitle("18 Presents [tmdbid-630220] [EmbyMovie-abc]"));
        Assert.True(TasteProfileHelpers.IsJunkTitle("128"));
        Assert.False(TasteProfileHelpers.IsJunkTitle("86"));
    }

    [Fact]
    public void ModelResponseParser_StripsThinkBlocksAndTrailingCommas()
    {
        var raw = """
            <think>Checking candidate {"index": 99} carefully...</think>
            ```json
            {"answer":"Top match","recommendations":[{"index":"2","reason":"Great thriller",}]}
            ```
            """;

        var parsed = Jellyfin.Plugin.StreamHub.Features.AiSearch.Recommend.ModelResponseParser.Parse(raw);
        Assert.NotNull(parsed);
        Assert.Equal("Top match", parsed!.Answer);
        Assert.Single(parsed.Recommendations);
        Assert.Equal(2, parsed.Recommendations[0].Index);
    }

    [Fact]
    public void OmniRouteChatClient_ExtractAssistantContent_HandlesPartsNullAndLegacyText()
    {
        Assert.Equal("hello", OmniRouteChatClient.ExtractAssistantContent("{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}"));
        Assert.Equal("ab", OmniRouteChatClient.ExtractAssistantContent("{\"choices\":[{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"a\"},{\"type\":\"text\",\"text\":\"b\"}]}}]}"));
        Assert.Equal("fallback", OmniRouteChatClient.ExtractAssistantContent("{\"choices\":[{\"text\":\"fallback\"}]}"));
        Assert.Equal(string.Empty, OmniRouteChatClient.ExtractAssistantContent("{\"choices\":[{\"message\":{\"content\":null}}]}"));
        Assert.Equal(string.Empty, OmniRouteChatClient.ExtractAssistantContent("{\"choices\":[]}"));
    }

    [Theory]
    [InlineData("Mad bull 34 75efc", "Mad bull 34")]
    [InlineData("Elf 17 b0061", "Elf 17")]
    [InlineData("Robot taekwon v 84 43e31", "Robot taekwon v 84")]
    [InlineData("Faced", "Faced")]
    public void StripCrypticHexSuffix_StripsTrailingHexHashesOnly(string input, string expected)
    {
        Assert.Equal(expected, Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetStreamProvider.StripCrypticHexSuffix(input));
    }

    [Fact]
    public void ExcludedTagSet_MatchesCaseInsensitiveGlobalAndRequestTags()
    {
        var config = new PluginConfiguration
        {
            RecommendationExcludedTags = "Kids, Archive"
        };
        var tags = UserTasteProfileService.BuildExcludedTagSet(config, "spoiler, custom");

        Assert.True(UserTasteProfileService.HasExcludedTag(new[] { "kids" }, tags));
        Assert.True(UserTasteProfileService.HasExcludedTag(new[] { "ARCHIVE" }, tags));
        Assert.True(UserTasteProfileService.HasExcludedTag(new[] { "Custom" }, tags));
        Assert.True(UserTasteProfileService.HasExcludedTag(new[] { config.MiscItemTag }, tags));
        Assert.False(UserTasteProfileService.HasExcludedTag(new[] { "sci-fi", "drama" }, tags));
    }

    [Fact]
    public void SelectWithRatios_Applies2DRatioAutoModeAndBackfill()
    {
        var candidates = new List<RecommendationItem>
        {
            new() { Title = "Anime Series 1", MediaType = "series", IsAnime = true },
            new() { Title = "Anime Series 2", MediaType = "series", IsAnime = true },
            new() { Title = "Anime Series 3", MediaType = "series", IsAnime = true },
            new() { Title = "Anime Series 4", MediaType = "series", IsAnime = true },
            new() { Title = "Anime Series 5", MediaType = "series", IsAnime = true },
            new() { Title = "Anime Series 5: Season 2", MediaType = "series", IsAnime = true },
            new() { Title = "Live Series 1", MediaType = "series", IsAnime = false },
            new() { Title = "Live Series 2", MediaType = "series", IsAnime = false },
            new() { Title = "Live Series 3", MediaType = "series", IsAnime = false },
            new() { Title = "Anime Movie 1", MediaType = "movie", IsAnime = true },
            new() { Title = "Live Movie 1", MediaType = "movie", IsAnime = false }
        };

        var config = new PluginConfiguration();
        var profile = new UserTasteProfile { SeriesAffinityRatio = 0.8, AnimeAffinityRatio = 0.6 };
        var explicitReq = new RecommendationRequest { UserId = Guid.NewGuid(), MediaType = "mix_all", SeriesRatioPct = 80, AnimeRatioPct = 60 };
        var picked = AiRecommendationService.SelectWithRatios(candidates, explicitReq, profile, config, 10);

        Assert.Equal(10, picked.Count);
        Assert.Equal(8, picked.FindAll(i => i.MediaType == "series").Count);
        Assert.Equal(2, picked.FindAll(i => i.MediaType == "movie").Count);
        Assert.Equal(6, picked.FindAll(i => i.IsAnime).Count);
        Assert.DoesNotContain(picked, i => i.Title == "Anime Series 5: Season 2");

        // Auto mode (-1) reads from UserTasteProfile ratios.
        var autoReq = new RecommendationRequest { UserId = Guid.NewGuid(), MediaType = "mix_all" };
        var (autoSeries, autoAnime) = AiRecommendationService.ResolveEffectiveRatios(autoReq, profile, config);
        Assert.Equal(80, autoSeries);
        Assert.Equal(60, autoAnime);

        // Graceful backfill when anime buckets run short.
        var sparse = new List<RecommendationItem>
        {
            new() { Title = "Only Anime", MediaType = "series", IsAnime = true },
            new() { Title = "Live A", MediaType = "series", IsAnime = false },
            new() { Title = "Live B", MediaType = "series", IsAnime = false },
            new() { Title = "Live Film", MediaType = "movie", IsAnime = false }
        };
        var backfilled = AiRecommendationService.SelectWithRatios(sparse, explicitReq, profile, config, 4);
        Assert.Equal(4, backfilled.Count);
    }

    [Fact]
    public void ScoreLocalCandidate_AppliesEarlyDropPenaltyOnlyWhenEnabled()
    {
        var profile = new UserTasteProfile
        {
            AnimeAffinityRatio = 0.6,
            GenreWeights = new Dictionary<string, double> { ["Drama"] = 6.0 },
            EarlyDropGenrePenalties = new Dictionary<string, double> { ["Romance"] = 0.7 },
            DroppedFranchiseKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dropped saga" }
        };

        var candidate = new LocalMediaCandidate
        {
            Title = "Dropped Saga: Part 2",
            Year = 2022,
            MediaType = "tv",
            CommunityRating = 8.0,
            Genres = new List<string> { "Drama", "Romance" },
            Overview = "A sequel to a dropped show.",
            TmdbId = 42,
            EpisodeCount = 12
        };

        var withPenalty = AiRecommendationService.ScoreLocalCandidate(candidate, profile, 6, enableEarlyDropPenalty: true);
        var withoutPenalty = AiRecommendationService.ScoreLocalCandidate(candidate, profile, 6, enableEarlyDropPenalty: false);
        Assert.True(withoutPenalty - withPenalty > 30.0, $"Expected drop penalty > 30, got {withoutPenalty - withPenalty:F2}");
    }

    [Fact]
    public void SelectFallbackItems_AndConfigDefaults_AreAutoAndRespectExcludeInProgress()
    {
        var config = new PluginConfiguration();
        Assert.Equal(-1, config.RecommendationSeriesRatioPct);
        Assert.Equal(-1, config.RecommendationAnimeRatioPct);
        Assert.Equal(string.Empty, config.RecommendationExcludedTags);
        Assert.True(config.RecommendationExcludeInProgress);
        Assert.True(config.RecommendationEnableEarlyDropPenalty);

        var profile = new UserTasteProfile { SeriesAffinityRatio = 0.5, AnimeAffinityRatio = 0.5 };
        var req = new RecommendationRequest { UserId = Guid.NewGuid(), MediaType = "mix_all", ExcludeInProgress = false };
        var candidates = new List<ScoredDiscoveryCandidate>
        {
            new()
            {
                Item = new AnimeDiscoverItem("1", "Active Show", "Great series", null, 8.5, 2023, "seerr", "active-show", "tv", 1000, "en", new[] { 18 }),
                Score = 90.0,
                GenreAffinity = 0.8
            }
        };

        var kept = SeerrDiscoveryScorer.SelectFallbackItems(candidates, new HashSet<string>(), null, req, config, 1, 1, 1, profile);
        Assert.Single(kept);
        var excluded = SeerrDiscoveryScorer.SelectFallbackItems(candidates, new HashSet<string> { "active show" }, null, req, config, 1, 1, 1, profile);
        Assert.Empty(excluded);
    }
}
