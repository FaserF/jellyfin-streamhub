using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services.Newsletter;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class NewsletterDigestTests
{
    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    [Fact]
    public void ResolveEffectiveIncludeAnime_AllowsAnimeFansEvenWhenGlobalExcludeEnabled()
    {
        var config = new PluginConfiguration
        {
            NewsletterExcludeAnime = true,
            NewsletterEnableAiPersonalization = true,
            NewsletterAnimeOptOutUsers = "optout-user"
        };

        Assert.True(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("fan", "fan@example.com", null, config, animeAffinityRatio: 0.20));
        Assert.True(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("fan", "fan@example.com", null, config, animeAffinityRatio: 0.65));
        Assert.False(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("casual", "casual@example.com", null, config, animeAffinityRatio: 0.19));
        Assert.False(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("optout-user", "x@example.com", null, config, animeAffinityRatio: 0.90));
        Assert.False(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("fan", "fan@example.com", new NewsletterUserPreference { IncludeAnime = false }, config, animeAffinityRatio: 0.90));
    }

    [Fact]
    public void BuildHtml_RendersThreePersonalizedDigestSectionsInGermanAndEnglish()
    {
        var digest = new WeeklyDigestResponse
        {
            UserId = Guid.NewGuid(),
            Username = "alice",
            NewEpisodesForYou = new List<CatchUpEpisodeItem>
            {
                new() { SeriesTitle = "Starlight Odyssey", NextEpisodeLabel = "S02E01", NextEpisodeTitle = "The Return", IsAnime = true, Rating = 8.7 }
            },
            NewInJellyfinForYou = new List<RecommendationItem>
            {
                new() { Title = "Andor", MediaType = "series", Year = 2022, Rating = 8.4, Reason = "Matches your sci-fi taste" }
            },
            WeekendGemsAndSeerr = new List<RecommendationItem>
            {
                new() { Title = "Ex Machina", MediaType = "movie", Year = 2014, Rating = 7.7, TmdbId = 264660, Reason = "Weekend hidden gem" }
            }
        };

        var cfgDe = new PluginConfiguration { NewsletterLanguage = "de", NewsletterSeerrUrl = "https://seerr.example.com" };
        var htmlDe = NewsletterHtmlBuilder.BuildHtml(
            Array.Empty<NewsletterEntry>(),
            Array.Empty<NewsletterEntry>(),
            DateTime.UtcNow.AddDays(-7),
            DateTime.UtcNow,
            "https://jf.example.com",
            12,
            cfgDe,
            weeklyDigest: digest);

        var decodedDe = System.Net.WebUtility.HtmlDecode(htmlDe);
        Assert.Contains("Neue Folgen deiner Serien & Animes", decodedDe);
        Assert.Contains("Neu in Jellyfin — Für dich kuratiert", decodedDe);
        Assert.Contains("Hidden Gems & Seerr-Tipps fürs Wochenende", decodedDe);
        Assert.Contains("Starlight Odyssey · S02E01", decodedDe);
        Assert.Contains("https://seerr.example.com/movie/264660", htmlDe);

        var cfgEn = new PluginConfiguration { NewsletterLanguage = "en" };
        var htmlEn = NewsletterHtmlBuilder.BuildHtml(
            Array.Empty<NewsletterEntry>(),
            Array.Empty<NewsletterEntry>(),
            DateTime.UtcNow.AddDays(-7),
            DateTime.UtcNow,
            "https://jf.example.com",
            12,
            cfgEn,
            weeklyDigest: digest);

        var decodedEn = System.Net.WebUtility.HtmlDecode(htmlEn);
        Assert.Contains("New Episodes for Your Series & Anime", decodedEn);
        Assert.Contains("New in Jellyfin — Curated for You", decodedEn);
        Assert.Contains("Hidden Gems & Seerr Picks for the Weekend", decodedEn);
    }

    [Fact]
    public async Task BuildWeeklyDigestForUserAsync_ReusesWarmCacheAndTracksNewsletterSurface()
    {
        var tempCache = Path.Combine(Path.GetTempPath(), $"nl_cache_{Guid.NewGuid():N}.json");
        var tempPrefs = Path.Combine(Path.GetTempPath(), $"nl_prefs_{Guid.NewGuid():N}");
        try
        {
            var userId = Guid.NewGuid();
            var cacheStore = new RecommendationCacheStore(tempCache);
            cacheStore.SaveWeeklyDigest(userId, "alice", new WeeklyDigestResponse
            {
                UserId = userId,
                Username = "alice",
                NewInJellyfinForYou = new List<RecommendationItem> { new() { Title = "Severance", MediaType = "series" } }
            });

            var libMgr = new Mock<ILibraryManager>();
            var svc = new JellyfinNewsletterService(
                libMgr.Object,
                new DummyHttpClientFactory(),
                NullLogger<JellyfinNewsletterService>.Instance,
                preferencesStore: new NewsletterUserPreferencesStore(tempPrefs),
                cacheStore: cacheStore);

            var digest = await svc.BuildWeeklyDigestForUserAsync(userId, new PluginConfiguration { NewsletterLanguage = "de" }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(digest.CacheHit);
            Assert.Equal("de", digest.Language);
            Assert.Single(digest.NewInJellyfinForYou);
            Assert.True(cacheStore.GetUserEntry(userId)?.LastAccessedBySurfaceUtc.ContainsKey("newsletter"));
        }
        finally
        {
            if (File.Exists(tempCache)) File.Delete(tempCache);
            if (Directory.Exists(tempPrefs)) Directory.Delete(tempPrefs, recursive: true);
        }
    }

    [Fact]
    public void NewsletterAiPersonalizer_ParseScores_HandlesThinkTagsAndFences()
    {
        var raw = "<think>scoring items</think>\n```json\n{\"scores\":{\"m1\":91,\"s1\":\"78%\"}}\n```";
        var keyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["m1"] = "movie-1", ["s1"] = "series-1" };
        var parsed = NewsletterAiPersonalizer.ParseScores(raw, keyMap);
        Assert.Equal(91, parsed["movie-1"]);
        Assert.Equal(78, parsed["series-1"]);
    }

    [Fact]
    public void FilterByWatchState_ExcludesWatchedAndInProgressByDefault_KeepsCatchUpNewRegularEpisodes_AndRespectsOptIn()
    {
        var movies = new List<NewsletterEntry>
        {
            new("m1", "Watched Movie (Remaster)", "Silo", 2024, 8.0, DateTime.UtcNow, "Plot", null, null, TmdbId: 1001),
            new("m2", "In Progress Movie", "Emby", 2024, 8.2, DateTime.UtcNow, "Plot", null, null),
            new("m3", "Brand New Movie", "Local", 2026, 8.5, DateTime.UtcNow, "Plot", null, null, TmdbId: 1003)
        };
        var series = new List<NewsletterEntry>
        {
            new("s1", "Completed Series", "Local", 2022, 8.6, DateTime.UtcNow, "Plot", null, null, TmdbId: 2001),
            new("s2", "Ongoing Anime", "Local", 2023, 8.8, DateTime.UtcNow, "Plot", null, null, IsAnime: true, TmdbId: 2002),
            new("s3", "Brand New Series", "Local", 2026, 8.4, DateTime.UtcNow, "Plot", null, null, TmdbId: 2003)
        };

        var watchState = new UserWatchStateSets(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "in progress movie", "completed series", "ongoing anime" },
            new HashSet<int> { 1001, 2001, 2002 },
            new Dictionary<string, CatchUpEpisodeItem>(StringComparer.OrdinalIgnoreCase)
            {
                ["ongoing anime"] = new() { SeriesTitle = "Ongoing Anime", NextEpisodeLabel = "S02E05", NewEpisodeCount = 2, IsAnime = true }
            },
            new Dictionary<int, CatchUpEpisodeItem>
            {
                [2002] = new() { SeriesTitle = "Ongoing Anime", NextEpisodeLabel = "S02E05", NewEpisodeCount = 2, IsAnime = true }
            });

        // Default: IncludeWatchedOrInProgress == false
        var (filteredMovies, filteredSeries, catchUp) = JellyfinNewsletterService.FilterByWatchState(
            movies, series, watchState, includeWatchedOrInProgress: false, isDe: true);
        Assert.Single(filteredMovies);
        Assert.Equal("Brand New Movie", filteredMovies[0].Title);
        Assert.Single(filteredSeries);
        Assert.Equal("Brand New Series", filteredSeries[0].Title);
        Assert.Single(catchUp);
        Assert.Equal("Ongoing Anime", catchUp[0].SeriesTitle);
        Assert.Contains("+2 neue Folgen", catchUp[0].Reason);

        // Opt-in: IncludeWatchedOrInProgress == true keeps everything
        var (optMovies, optSeries, optCatchUp) = JellyfinNewsletterService.FilterByWatchState(
            movies, series, watchState, includeWatchedOrInProgress: true, isDe: true);
        Assert.Equal(3, optMovies.Count);
        Assert.Equal(3, optSeries.Count);
        Assert.Single(optCatchUp);
    }

    [Fact]
    public async Task PreferencesStore_PersistsIncludeWatchedOrInProgress_AndDefaultIsFalseAndAiPersonalizationDefaultTrue()
    {
        var tempPrefs = Path.Combine(Path.GetTempPath(), $"nl_watched_{Guid.NewGuid():N}");
        try
        {
            Assert.True(new PluginConfiguration().NewsletterEnableAiPersonalization);

            var store = new NewsletterUserPreferencesStore(tempPrefs);
            var uid = Guid.NewGuid();
            var def = await store.GetOrDefaultAsync(uid, "bob", TestContext.Current.CancellationToken);
            Assert.False(def.IncludeWatchedOrInProgress);

            await store.UpsertAsync(new NewsletterUserPreference
            {
                UserId = uid,
                Username = "bob",
                Enabled = true,
                IncludeWatchedOrInProgress = true
            }, TestContext.Current.CancellationToken);

            var reloaded = new NewsletterUserPreferencesStore(tempPrefs);
            var loaded = await reloaded.GetAsync(uid, TestContext.Current.CancellationToken);
            Assert.NotNull(loaded);
            Assert.True(loaded!.IncludeWatchedOrInProgress);
        }
        finally
        {
            if (Directory.Exists(tempPrefs)) Directory.Delete(tempPrefs, recursive: true);
        }
    }

    [Fact]
    public void BuildHtml_ContainsSelfServiceCustomizeLink()
    {
        var html = NewsletterHtmlBuilder.BuildHtml(
            Array.Empty<NewsletterEntry>(),
            Array.Empty<NewsletterEntry>(),
            DateTime.UtcNow.AddDays(-7),
            DateTime.UtcNow,
            "https://jf.example.com",
            12,
            new PluginConfiguration { NewsletterLanguage = "de" },
            unsubscribeUrl: "https://jf.example.com/StreamHub/Newsletter/Unsubscribe?token=abc");
        Assert.Contains("Newsletter-Einstellungen anpassen", html);
        Assert.Contains("/StreamHub/Newsletter/SelfService", html);
        Assert.Contains("Newsletter abbestellen", html);
    }
}
