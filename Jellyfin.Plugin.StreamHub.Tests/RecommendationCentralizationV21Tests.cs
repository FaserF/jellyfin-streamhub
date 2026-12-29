using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class RecommendationCentralizationV21Tests
{
    [Fact]
    public void UnifiedRatingReader_RatingsJson0To10TakesPrecedence_AndSkipsGenericSeasonTitle()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"streamhub-ratings-{Guid.NewGuid():N}");
        try
        {
            var userId = Guid.Parse("c24de2a9-fe36-4456-9746-e53b80490646");
            var deathMarchId = Guid.NewGuid();
            var seasonItemId = Guid.NewGuid();

            Directory.CreateDirectory(Path.Combine(tempDir, "aisearch", "ratings"));
            Directory.CreateDirectory(Path.Combine(tempDir, "ratings"));

            File.WriteAllText(
                Path.Combine(tempDir, "aisearch", "ratings", $"{userId:N}.json"),
                JsonSerializer.Serialize(new
                {
                    Ratings = new[]
                    {
                        new { ItemId = deathMarchId.ToString("N"), Stars = 5, Title = "Death March", RatedAt = "2026-12-01T00:00:00Z" }
                    }
                }));

            File.WriteAllText(
                Path.Combine(tempDir, "ratings", "ratings.json"),
                JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        userId = userId.ToString("D"),
                        itemId = deathMarchId.ToString("D"),
                        tmdbId = "73223",
                        rating = 4.8,
                        title = "Death March",
                        mediaType = "Series"
                    },
                    new
                    {
                        userId = userId.ToString("D"),
                        itemId = seasonItemId.ToString("D"),
                        tmdbId = "91272",
                        rating = 9.0,
                        title = "Staffel 1",
                        mediaType = "Series"
                    }
                }));

            var reader = new UnifiedRatingReader(tempDir);
            var ratings = reader.ReadForUser(userId);

            // 0-10 store MUST override 5 stars (10.0) -> 4.8.
            Assert.Equal(4.8, ratings.ResolveRating(deathMarchId, 73223, "tv", "Death March"));
            // Generic "Staffel 1" MUST NOT be indexed by title key, but MUST keep itemId and tmdb key.
            Assert.False(ratings.ByTitleKey.ContainsKey("staffel 1"));
            Assert.DoesNotContain("staffel 1", ratings.RatedExclusionKeys);
            Assert.Equal(9.0, ratings.ResolveRating(seasonItemId, null, "tv", null));
            Assert.Equal(9.0, ratings.ResolveRating(null, 91272, "tv", "Unknown"));
            Assert.Contains("tmdb:tv:91272", ratings.RatedExclusionKeys);
            Assert.Contains("death march", ratings.RatedExclusionKeys);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void OwnedOrRatedExclusion_WorksBeyond160Titles()
    {
        var profile = new UserTasteProfile();
        for (var i = 0; i < 320; i++)
        {
            profile.OwnedTitleKeys.Add($"filler show {i}");
        }

        profile.OwnedTitleKeys.Add(RecommendationGenreHelpers.NormalizeTitleKey("The Rising of the Shield Hero"));
        profile.OwnedTmdbKeys.Add("tmdb:tv:83095");
        profile.RatedExclusionKeys.Add("the rising of the shield hero");

        Assert.True(UserTasteProfileService.IsOwnedOrRated(profile, "The Rising of the Shield Hero", 83095, "tv"));
        Assert.True(UserTasteProfileService.IsOwnedOrRated(profile, "The Rising of the Shield Hero Season 3", null, "tv"));
        Assert.False(UserTasteProfileService.IsOwnedOrRated(profile, "Brand New Sci-Fi Mystery", 999999, "tv"));
    }

    [Fact]
    public void ContinuingSeriesDetector_RejectsBulkImport_AcceptsGenuineReturningShow()
    {
        var bulkEpisodes = Enumerable.Range(1, 114)
            .Select(i => new EpisodeReleaseEntry(1 + (i / 24), 1 + (i % 24), AddedDaysAgo: 2, PremiereDaysAgo: 3000 - i))
            .ToList();
        var bulkInput = new ContinuingSeriesInput
        {
            Title = "2 Broke Girls",
            IsAnime = false,
            IsFavorite = false,
            LastPlayedDaysAgo = 5,
            PlayedRegularEpisodes = 6,
            TotalRegularEpisodes = 120,
            NewRegularEpisodes = bulkEpisodes
        };
        var bulkMatch = ContinuingSeriesDetector.Evaluate(bulkInput, new HashSet<string>());
        Assert.False(bulkMatch.IsEligible);

        var genuineInput = new ContinuingSeriesInput
        {
            Title = "Returning Show",
            IsAnime = true,
            IsFavorite = true,
            LastPlayedDaysAgo = 4,
            PlayedRegularEpisodes = 12,
            TotalRegularEpisodes = 14,
            NewRegularEpisodes = new[]
            {
                new EpisodeReleaseEntry(2, 1, AddedDaysAgo: 3, PremiereDaysAgo: 7),
                new EpisodeReleaseEntry(2, 2, AddedDaysAgo: 1, PremiereDaysAgo: 1)
            }
        };
        var genuineMatch = ContinuingSeriesDetector.Evaluate(genuineInput, new HashSet<string>());
        Assert.True(genuineMatch.IsEligible);
        Assert.Equal(2, genuineMatch.NewEpisodeCount);
    }

    [Fact]
    public void LanguageAffinity_DemotesUnmatchedHindiMovieBelowGermanOrEnglish()
    {
        var profile = new UserTasteSummary
        {
            GenreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["Drama"] = 5.0 },
            PreferredLanguages = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["de"] = 0.4, ["en"] = 0.4, ["ja"] = 0.2 },
            LanguageTaggedWatchCount = 20
        };
        var enMovie = new RecommendationCandidate { Title = "English Film", MediaType = "movie", Rating = 7.5, VoteCount = 500, Genres = ["Drama"], OriginalLanguage = "en", HasOverview = true };
        var hiMovie = new RecommendationCandidate { Title = "Hindi Film", MediaType = "movie", Rating = 7.5, VoteCount = 500, Genres = ["Drama"], OriginalLanguage = "hi", HasOverview = true };

        var enScore = TasteScorer.Score(enMovie, profile).Score;
        var hiScore = TasteScorer.Score(hiMovie, profile).Score;
        Assert.True(enScore > hiScore, $"Expected EN ({enScore}) > HI ({hiScore})");
    }

    [Fact]
    public void SeerrWatchProviders_ExtractsDeFlatrateFromBothJsonShapes()
    {
        const string objectShape = """{"watchProviders":{"results":{"DE":{"flatrate":[{"providerName":"Disney Plus"},{"providerName":"Amazon Prime Video"},{"providerName":"Disney Plus"}]}}}}""";
        using var doc1 = JsonDocument.Parse(objectShape);
        var p1 = SeerrBridgeService.ExtractDeFlatrateProviders(doc1.RootElement);
        Assert.Equal(new[] { "Disney Plus", "Amazon Prime Video" }, p1);

        const string arrayShape = """{"watchProviders":[{"iso_3166_1":"DE","flatrate":[{"providerName":"Netflix"}]}]}""";
        using var doc2 = JsonDocument.Parse(arrayShape);
        var p2 = SeerrBridgeService.ExtractDeFlatrateProviders(doc2.RootElement);
        Assert.Equal(new[] { "Netflix" }, p2);
    }

    [Fact]
    public void SeerrMediaDetails_ParsesMovieAndTvRuntimeAndDeProviders()
    {
        const string tvJson = """{"name":"Severance","firstAirDate":"2022-02-18","voteAverage":8.4,"voteCount":1800,"numberOfEpisodes":19,"episodeRunTime":[50],"originalLanguage":"en","posterPath":"/abc.jpg","genres":[{"id":18,"name":"Drama"}],"watchProviders":{"results":{"DE":{"flatrate":[{"providerName":"Apple TV Plus"}]}}}}""";
        var tv = SeerrBridgeService.ParseMediaDetailsJson(95396, "tv", tvJson);
        Assert.NotNull(tv);
        Assert.Equal(50, tv!.RuntimeMinutes);
        Assert.Equal(19, tv.NumberOfEpisodes);
        Assert.Equal(new[] { "Apple TV Plus" }, tv.StreamingProviders);

        const string movieJson = """{"title":"Arrival","releaseDate":"2016-11-11","voteAverage":7.6,"voteCount":17000,"runtime":116,"originalLanguage":"en"}""";
        var movie = SeerrBridgeService.ParseMediaDetailsJson(329865, "movie", movieJson);
        Assert.NotNull(movie);
        Assert.Equal(116, movie!.RuntimeMinutes);
    }

    [Fact]
    public void EveningPresets_Support7CanonicalPresetsAndQuickAnimeAlias()
    {
        Assert.Equal(7, EveningPresetSelector.Presets.Count);
        var alias = EveningPresetSelector.FindByKey("quick_anime");
        var anime = EveningPresetSelector.FindByKey("anime");
        Assert.NotNull(alias);
        Assert.NotNull(anime);
        Assert.Equal(anime!.Key, alias!.Key);
    }

    [Fact]
    public void PassesFilters_RejectsNullRatingOnSeerrWhenMinRatingPositive()
    {
        var cfg = new PluginConfiguration { RecommendationMinRating = 7.0 };
        var req = new RecommendationRequest { MediaType = "mix_all", MinRating = 7.0 };

        var seerrNull = new RecommendationItem { Title = "Unrated Wildcard", MediaType = "movie", MetadataSource = "llm-wildcard", Rating = null };
        Assert.False(AiRecommendationService.PassesFilters(seerrNull, req, cfg));

        var localUnrated = new RecommendationItem { Title = "Local Item", MediaType = "movie", MetadataSource = "local", Rating = null };
        Assert.True(AiRecommendationService.PassesFilters(localUnrated, req, cfg));
    }

    [Fact]
    public void AiSearchJs_HasSingleLocaleFunction()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Jellyfin.Plugin.StreamHub/Features/AiSearch/Web/ai-search.js"));
        Assert.True(File.Exists(path), $"Expected {path}");
        var content = File.ReadAllText(path);
        var matches = Regex.Matches(content, @"\bfunction\s+locale\s*\(");
        Assert.Single(matches);
    }

    [Fact]
    public void HasNonDefaultFilterOverrides_DetectsFiltersProperly()
    {
        Assert.False(AiRecommendationService.HasNonDefaultFilterOverrides(new EveningFeedRequest { MediaType = "mix_all" }));
        Assert.True(AiRecommendationService.HasNonDefaultFilterOverrides(new EveningFeedRequest { MediaType = "movies" }));
        Assert.True(AiRecommendationService.HasNonDefaultFilterOverrides(new EveningFeedRequest { MinYear = 2020 }));
        Assert.True(AiRecommendationService.HasNonDefaultFilterOverrides(new EveningFeedRequest { ExcludedGenres = "Horror" }));
        Assert.True(AiRecommendationService.HasNonDefaultFilterOverrides(new EveningFeedRequest { MoodPrompt = "cozy" }));
    }

    [Fact]
    public void ResolveEffectiveRatios_ClampsAutoMixedScopeForDiversity()
    {
        var cfg = new PluginConfiguration
        {
            RecommendationSeriesRatioPct = -1,
            RecommendationAnimeRatioPct = -1
        };
        var profile = new UserTasteProfile
        {
            SeriesAffinityRatio = 0.91,
            AnimeAffinityRatio = 0.88
        };

        var (seriesPct, animePct) = AiRecommendationService.ResolveEffectiveRatios(
            new RecommendationRequest { MediaType = "mix_all" },
            profile,
            cfg);
        Assert.Equal(80, seriesPct);
        Assert.Equal(75, animePct);

        var (moviesOnly, moviesAnime) = AiRecommendationService.ResolveEffectiveRatios(
            new RecommendationRequest { MediaType = "movies" },
            profile,
            cfg);
        Assert.Equal(0, moviesOnly);
        Assert.Equal(75, moviesAnime);

        var (overrideSeries, overrideAnime) = AiRecommendationService.ResolveEffectiveRatios(
            new RecommendationRequest { MediaType = "mix_all", SeriesRatioPct = 95, AnimeRatioPct = 100 },
            profile,
            cfg);
        Assert.Equal(95, overrideSeries);
        Assert.Equal(100, overrideAnime);
    }

    [Fact]
    public void SelectWithRatios_IncludesMoviesAndLiveActionFromHighAnimePool()
    {
        var cfg = new PluginConfiguration { RecommendationSeriesRatioPct = -1, RecommendationAnimeRatioPct = -1 };
        var profile = new UserTasteProfile { SeriesAffinityRatio = 0.91, AnimeAffinityRatio = 0.60 };
        var animeNames = new[] { "Frieren", "Dungeon Meshi", "Vinland Saga", "Mob Psycho", "Chainsaw Man", "Dandadan", "Pluto", "Orb", "Odd Taxi", "Bocchi", "Gintama", "Monster", "Mushishi", "Nana", "Erased", "Paranoia", "Steins Gate", "Trigun", "Samurai Champloo", "Kaguya" };
        var liveSeriesNames = new[] { "Andor", "Severance", "Silo", "Shogun", "Fallout", "Slow Horses", "The Bear", "Succession", "Chernobyl", "Mindhunter" };
        var liveMovieNames = new[] { "Arrival", "Blade Runner", "Interstellar", "Parasite", "Whiplash", "Memento", "Prisoners", "Zodiac", "Ex Machina", "Dune" };
        var animeMovieNames = new[] { "Spirited Away", "Akira", "Your Name", "Perfect Blue" };
        var candidates = new List<RecommendationItem>();
        foreach (var t in animeNames)
        {
            candidates.Add(new RecommendationItem { Title = t, MediaType = "series", IsAnime = true, Rating = 8.5 });
        }
        foreach (var t in liveSeriesNames)
        {
            candidates.Add(new RecommendationItem { Title = t, MediaType = "series", IsAnime = false, Rating = 8.2 });
        }
        foreach (var t in liveMovieNames)
        {
            candidates.Add(new RecommendationItem { Title = t, MediaType = "movie", IsAnime = false, Rating = 8.0 });
        }
        foreach (var t in animeMovieNames)
        {
            candidates.Add(new RecommendationItem { Title = t, MediaType = "movie", IsAnime = true, Rating = 8.4 });
        }

        var selected = AiRecommendationService.SelectWithRatios(
            candidates,
            new RecommendationRequest { MediaType = "mix_all" },
            profile,
            cfg,
            24);

        Assert.Equal(24, selected.Count);
        Assert.True(selected.Count(i => i.MediaType == "movie") >= 3, "Expected >= 3 movies");
        Assert.True(selected.Count(i => !i.IsAnime) >= 5, "Expected >= 5 live-action picks");
    }
}
