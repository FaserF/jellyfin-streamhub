using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class RecommendationHistoryTests
{
    [Fact]
    public void FranchiseMatcher_ExcludesAccentFoldedAndPrefixVariants()
    {
        var dismissed = new List<DismissedTitleEntry>
        {
            new() { Title = "Dragon Ball", Reason = FranchiseMatcher.ExcludedFranchiseReason },
            new() { Title = "Pokemon", Reason = FranchiseMatcher.ExcludedFranchiseReason },
            new() { Title = "Code Geass", Reason = "not_interested" }
        };

        var patterns = FranchiseMatcher.BuildFranchisePatterns(dismissed);
        Assert.Equal(2, patterns.Count);

        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Dragon Ball Super", patterns));
        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Super Dragon Ball Heroes", patterns));
        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Dragon Ball Z Kai", patterns));
        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Dragon Ball DAIMA", patterns));
        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Pokémon Horizons: The Series", patterns));
        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Pokémon: Indigo League", patterns));
        Assert.True(FranchiseMatcher.IsFranchiseExcluded("Pokemon Concierge", patterns));

        Assert.False(FranchiseMatcher.IsFranchiseExcluded("Record of Ragnarok", patterns));
        Assert.False(FranchiseMatcher.IsFranchiseExcluded("Dragon Quest: The Adventure of Dai", patterns));
        Assert.False(FranchiseMatcher.IsFranchiseExcluded("Code Geass: Lelouch of the Rebellion", patterns));
    }

    [Fact]
    public void FranchiseMatcher_CanonicalizesVariantsAndEnforcesOnePerFranchise()
    {
        Assert.Equal("dragon ball", FranchiseMatcher.CanonicalizeFranchiseKey("Dragon Ball Super"));
        Assert.Equal("dragon ball", FranchiseMatcher.CanonicalizeFranchiseKey("Super Dragon Ball Heroes"));
        Assert.Equal("dragon ball", FranchiseMatcher.CanonicalizeFranchiseKey("Dragon Ball Z"));
        Assert.Equal("pokemon", FranchiseMatcher.CanonicalizeFranchiseKey("Pokémon Horizons"));
        Assert.Equal("pokemon", FranchiseMatcher.CanonicalizeFranchiseKey("Pokemon Journeys"));

        var items = new[] { "Dragon Ball Super", "Record of Ragnarok", "Super Dragon Ball Heroes", "Our Last Crusade" };
        var deduped = FranchiseMatcher.EnforceOnePerFranchise(items, x => x, limit: 10);
        Assert.Equal(new[] { "Dragon Ball Super", "Record of Ragnarok", "Our Last Crusade" }, deduped);
    }

    [Fact]
    public void SelectSeedsForScope_FiltersLiveSeedsOutOfAnimeOnlyScope()
    {
        var profile = new UserTasteProfile
        {
            DiverseSeeds = new List<TasteSeedEntry>
            {
                new(1, "tv", "Stranger Things", IsAnime: false, Score: 120, LastPlayed: DateTime.UtcNow, Genres: new[] { "Sci-Fi", "Drama" }, Slot: "top"),
                new(2, "tv", "Sword Art Online", IsAnime: true, Score: 110, LastPlayed: DateTime.UtcNow.AddDays(-200), Genres: new[] { "Action", "Fantasy" }, Slot: "top"),
                new(3, "tv", "KonoSuba", IsAnime: true, Score: 90, LastPlayed: DateTime.UtcNow.AddDays(-2), Genres: new[] { "Comedy", "Fantasy" }, Slot: "recent"),
                new(4, "tv", "Classroom of the Elite", IsAnime: true, Score: 85, LastPlayed: DateTime.UtcNow.AddDays(-40), Genres: new[] { "Mystery", "Drama" }, Slot: "genre"),
                new(5, "tv", "Sword Art Online Alternative", IsAnime: true, Score: 80, LastPlayed: DateTime.UtcNow.AddDays(-50), Genres: new[] { "Action" }, Slot: "top")
            }
        };

        var animeSeeds = SeerrDiscoveryScorer.SelectSeedsForScope(profile, includeMovies: false, includeSeries: true, animeOnly: true, maxSeeds: 10);
        Assert.DoesNotContain(animeSeeds, s => s.Title == "Stranger Things");
        Assert.DoesNotContain(animeSeeds, s => s.Title == "Sword Art Online Alternative");
        Assert.Equal(3, animeSeeds.Count);
        Assert.Equal("Sword Art Online", animeSeeds[0].Title);
        Assert.Equal("KonoSuba", animeSeeds[1].Title);
        Assert.Equal("Classroom of the Elite", animeSeeds[2].Title);
    }

    [Fact]
    public void PeopleAffinityBoostAndMultiSignalReason_CombineMultipleSignals()
    {
        var favs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Yuki Kaji", "Hiroyuki Sawano" };
        var boost = RecommendationScoreAdjuster.ComputePeopleAffinityBoost(
            new[] { "Yuki Kaji", "Someone Else", "Hiroyuki Sawano" }, favs, out var matched);
        Assert.Equal(5.0, boost);
        Assert.Equal(2, matched.Count);

        var profile = new UserTasteProfile { P25Year = 2018, P75Year = 2025 };
        profile.GenreWeights["Action"] = 12.0;
        profile.GenreWeights["Fantasy"] = 10.0;
        var scored = new ScoredDiscoveryCandidate
        {
            Item = new AnimeDiscoverItem("100", "Consensus Gem", "Great story.", null, 8.3, 2022, "seerr", "consensus-gem", "tv", 500, "ja"),
            Genres = new List<string> { "Animation", "Action & Adventure", "Sci-Fi & Fantasy" },
            MatchedPeople = matched,
            Score = 88.0,
            IsAnime = true
        };
        scored.MatchedSeeds.Add("Sword Art Online");
        scored.MatchedSeeds.Add("Wistoria: Wand and Sword");

        var reason = SeerrDiscoveryScorer.BuildMultiSignalReason(scored, profile);
        Assert.Contains("Matches Action & Adventure/Sci-Fi & Fantasy", reason);
        Assert.Contains("2022 fits your 2018–2025 era", reason);
        Assert.Contains("Features Yuki Kaji, Hiroyuki Sawano", reason);
        Assert.Contains("Multi-seed overlap: Sword Art Online, Wistoria: Wand and Sword", reason);
    }

    [Fact]
    public void SelectFallbackItems_CapsSingleSoleSeedAndExcludesFranchises()
    {
        var profile = new UserTasteProfile { AnimeAffinityRatio = 1.0, SeriesAffinityRatio = 1.0 };
        var cfg = new PluginConfiguration { RecommendationMinRating = 7.0, RecommendationMinVoteCount = 50 };
        var req = new RecommendationRequest { MediaType = "anime_series", Count = 3 };

        ScoredDiscoveryCandidate Make(string id, string title, double score, params string[] seeds)
        {
            var c = new ScoredDiscoveryCandidate
            {
                Item = new AnimeDiscoverItem(id, title, "desc", null, 8.2, 2022, "seerr", id, "tv", 400, "ja"),
                Genres = new List<string> { "Animation", "Action" },
                Score = score,
                IsAnime = true,
                FromSeedRecommendation = seeds.Length > 0
            };
            foreach (var s in seeds) c.MatchedSeeds.Add(s);
            return c;
        }

        var pool = new List<ScoredDiscoveryCandidate>
        {
            Make("1", "Dragon Ball DAIMA", 99, "Naruto Shippuden"),
            Make("2", "Alpha Show", 95, "Naruto Shippuden"),
            Make("3", "Beta Show", 94, "Naruto Shippuden"),
            Make("4", "Gamma Show", 93, "Naruto Shippuden"),
            Make("5", "Diverse Gem", 90, "Sword Art Online", "KonoSuba")
        };

        var patterns = FranchiseMatcher.BuildFranchisePatterns(new[]
        {
            new DismissedTitleEntry { Title = "Dragon Ball", Reason = FranchiseMatcher.ExcludedFranchiseReason }
        });

        var picked = SeerrDiscoveryScorer.SelectFallbackItems(
            pool, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, req, cfg, 0, 3, 3, profile, patterns);

        Assert.DoesNotContain(picked, x => x.Title.Contains("Dragon Ball", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(picked, x => x.Title == "Diverse Gem");
        Assert.Equal(2, picked.Count(x => x.Title is "Alpha Show" or "Beta Show" or "Gamma Show"));
    }

    [Fact]
    public void SeerrMediaDetails_ParsesCreditsNames()
    {
        const string json = """
            {
              "name": "Sample Anime",
              "firstAirDate": "2023-04-01",
              "voteAverage": 8.4,
              "voteCount": 420,
              "numberOfEpisodes": 24,
              "originalLanguage": "ja",
              "createdBy": [{"name": "Creator One"}],
              "credits": {
                "cast": [{"name": "Yuki Kaji"}, {"name": "Aoi Yuki"}],
                "crew": [{"name": "Dir Name", "job": "Director"}, {"name": "Other", "job": "Grip"}]
              },
              "genres": [{"name": "Animation"}]
            }
            """;

        var details = SeerrBridgeService.ParseMediaDetailsJson(999, "tv", json);
        Assert.NotNull(details);
        Assert.NotNull(details!.Credits);
        Assert.Contains("Creator One", details.Credits!);
        Assert.Contains("Yuki Kaji", details.Credits!);
        Assert.Contains("Dir Name", details.Credits!);
        Assert.DoesNotContain("Other", details.Credits!);
    }
}
