using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services.Newsletter;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class NewsletterSelfServiceTests
{
    [Fact]
    public void UnsubscribeToken_SignVerifyTamperAndExpiry()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "nl_hmac_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new NewsletterUserPreferencesStore(tempDir);
            var config = new PluginConfiguration { StreamSigningSecret = "test-signing-secret-1234567890" }; // gitleaks:allow
            var userId = Guid.NewGuid();
            var issuedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

            var token = store.CreateUnsubscribeToken(userId, config, issuedAt);
            Assert.True(store.ValidateUnsubscribeToken(token, out var parsedId, config, issuedAt.AddDays(30)));
            Assert.Equal(userId, parsedId);

            // Tampered payload or signature must fail
            var parts = token.Split('.');
            Assert.Equal(2, parts.Length);
            var tamperedSig = parts[0] + "." + (parts[1][0] == 'a' ? "b" : "a") + parts[1][1..];
            Assert.False(store.ValidateUnsubscribeToken(tamperedSig, out _, config, issuedAt.AddDays(1)));

            // Different secret must fail
            var otherConfig = new PluginConfiguration { StreamSigningSecret = "different-secret-0987654321" };
            Assert.False(store.ValidateUnsubscribeToken(token, out _, otherConfig, issuedAt.AddDays(1)));

            // Expired (> 90 days) must fail
            Assert.False(store.ValidateUnsubscribeToken(token, out _, config, issuedAt.AddDays(91)));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreferencesStore_PersistsUpsertEmailOverrideUnsubscribeAndLastSent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "nl_prefs_" + Guid.NewGuid().ToString("N"));
        try
        {
            var userId = Guid.NewGuid();
            var store = new NewsletterUserPreferencesStore(tempDir);
            await store.UpsertAsync(new NewsletterUserPreference
            {
                UserId = userId,
                Username = "Alice",
                Enabled = true,
                IncludeAnime = true,
                ContentScope = "movies",
                Frequency = "biweekly",
                Language = "de",
                EmailOverride = "alice.custom@example.com"
            }, TestContext.Current.CancellationToken);

            var sentTime = new DateTime(2026, 12, 10, 15, 30, 0, DateTimeKind.Utc);
            await store.MarkSentAsync(userId, "Alice", sentTime, TestContext.Current.CancellationToken);

            // Reload from a fresh store instance to verify disk persistence
            var reloadedStore = new NewsletterUserPreferencesStore(tempDir);
            var loaded = await reloadedStore.GetAsync(userId, TestContext.Current.CancellationToken);
            Assert.NotNull(loaded);
            Assert.True(loaded!.Enabled);
            Assert.True(loaded.IncludeAnime);
            Assert.Equal("movies", loaded.ContentScope);
            Assert.Equal("biweekly", loaded.Frequency);
            Assert.Equal("de", loaded.Language);
            Assert.Equal("alice.custom@example.com", loaded.EmailOverride);
            Assert.Equal(sentTime, loaded.LastSentUtc);

            await reloadedStore.MarkUnsubscribedAsync(userId, "Alice", TestContext.Current.CancellationToken);
            var afterUnsub = await reloadedStore.GetAsync(userId, TestContext.Current.CancellationToken);
            Assert.NotNull(afterUnsub);
            Assert.False(afterUnsub!.Enabled);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UserExclusionAndAnimeOptOutLists_MatchConfiguredUsers()
    {
        var config = new PluginConfiguration
        {
            NewsletterExcludeAnime = false,
            NewsletterExcludedUsers = "Lorenz,Adri,Samuel,e2e-test",
            NewsletterAnimeOptOutUsers = "Werner,Lorenz,Nico,Flo"
        };

        Assert.True(JellyfinNewsletterService.IsUserInList(config.NewsletterExcludedUsers, "Lorenz", "lorenz@example.com"));
        Assert.True(JellyfinNewsletterService.IsUserInList(config.NewsletterExcludedUsers, "Adri", null));
        Assert.True(JellyfinNewsletterService.IsUserInList(config.NewsletterExcludedUsers, null, "samuel@example.com"));
        Assert.True(JellyfinNewsletterService.IsUserInList(config.NewsletterExcludedUsers, "e2e-test", null));
        Assert.False(JellyfinNewsletterService.IsUserInList(config.NewsletterExcludedUsers, "Werner", "werner@example.com"));

        Assert.False(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("Werner", "werner@example.com", null, config));
        Assert.False(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("Nico", "nico@example.com", null, config));
        Assert.False(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("Flo", "flo@example.com", null, config));
        Assert.True(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("Max", "max@example.com", null, config));

        // Explicit user preference overrides opt-out list
        var explicitOptIn = new NewsletterUserPreference { IncludeAnime = true };
        Assert.True(JellyfinNewsletterService.ResolveEffectiveIncludeAnime("Werner", "werner@example.com", explicitOptIn, config));
    }

    [Fact]
    public void BuildHtml_GermanLocalizationEpisodeBadgesMoreAdditionsAndFooterLinks()
    {
        var movies = new List<NewsletterEntry>();
        for (var i = 1; i <= 5; i++)
        {
            movies.Add(new NewsletterEntry(
                $"m{i}",
                $"Film {i}",
                i % 2 == 0 ? "Local" : "AnimeKai",
                2024,
                8.0 + i * 0.1,
                new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc),
                $"Handlung {i}",
                null,
                $"https://jf.example.com/web/#/details?id=m{i}"));
        }

        var series = new List<NewsletterEntry>
        {
            new("s1", "Severance", "Local", 2022, 8.7, new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc),
                "Lumon Industries", null, "https://jf.example.com/web/#/details?id=s1",
                NewEpisodeCount: 4, EpisodeRange: "S02E01–E04"),
            new("s2", "Silo", "Local", 2023, 8.2, new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc),
                "Underground silo", null, "https://jf.example.com/web/#/details?id=s2",
                NewEpisodeCount: 1, EpisodeRange: "S01E01")
        };

        var config = new PluginConfiguration { NewsletterLanguage = "de" };
        var html = NewsletterHtmlBuilder.BuildHtml(
            movies,
            series,
            new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            "https://jf.example.com",
            maxDisplayedItems: 2,
            config: config,
            selfServiceUrl: "https://jf.example.com/StreamHub/Newsletter/SelfService",
            unsubscribeUrl: "https://jf.example.com/StreamHub/Newsletter/Unsubscribe?token=abc.def");

        // Source counts must count Local and AnimeKai as Jellyfin (non-zero)
        Assert.True(NewsletterHtmlBuilder.IsLocalJellyfinSource("Local"));
        Assert.True(NewsletterHtmlBuilder.IsLocalJellyfinSource("Jellyfin"));
        Assert.True(NewsletterHtmlBuilder.IsLocalJellyfinSource("AnimeKai"));
        Assert.False(NewsletterHtmlBuilder.IsLocalJellyfinSource("Emby"));

        // Strict DE localization (no English default leakage)
        var decoded = System.Net.WebUtility.HtmlDecode(html);
        Assert.Contains("<html lang=\"de\"", html);
        Assert.Contains("Medien-Highlights", decoded);
        Assert.Contains("Neue Filme", decoded);
        Assert.Contains("Neue Serien & Folgen", decoded);
        Assert.Contains("Hinzugefügt am 10.12.2026", decoded);
        Assert.Contains("Jetzt ansehen", decoded);
        Assert.Contains("Weitere Neuzugänge", decoded);
        Assert.Contains("Newsletter-Einstellungen anpassen", decoded);
        Assert.Contains("Newsletter abbestellen", decoded);
        Assert.DoesNotContain("Media Highlights", decoded);
        Assert.DoesNotContain("Discover now", decoded);
        Assert.DoesNotContain("New additions from", decoded);
        Assert.DoesNotContain("Added on", decoded);

        // Episode range badges
        Assert.Contains("S02E01–E04 · 4 neue Folgen", decoded);
        Assert.Contains("S01E01 · 1 neue Folge", decoded);

        // Self-service & signed unsubscribe footer links
        Assert.Contains("https://jf.example.com/StreamHub/Newsletter/SelfService", html);
        Assert.Contains("https://jf.example.com/StreamHub/Newsletter/Unsubscribe?token=abc.def", html);
    }

    [Fact]
    public void FormatEpisodeRange_HandlesSingleSameSeasonAndCrossSeason()
    {
        Assert.Equal("S01E01", JellyfinNewsletterService.FormatEpisodeRange(new (int?, int?)[] { (1, 1) }));
        Assert.Equal("S02E01–E04", JellyfinNewsletterService.FormatEpisodeRange(new (int?, int?)[] { (2, 4), (2, 1), (2, 2), (2, 3) }));
        Assert.Equal("S01E10–S02E02", JellyfinNewsletterService.FormatEpisodeRange(new (int?, int?)[] { (1, 10), (2, 1), (2, 2) }));
        Assert.Null(JellyfinNewsletterService.FormatEpisodeRange(Array.Empty<(int?, int?)>()));
    }

    [Fact]
    public void BuildHtml_DigestFirstMode_OmitsStaticOverflowAndUsesCuratedFirst()
    {
        var movies = new List<NewsletterEntry>
        {
            new("m1", "Static Movie", "Local", 2025, 7.5, new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc),
                "Should only appear in fallback", null, "https://jf.example.com/web/#/details?id=m1")
        };
        var itemId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var digest = new Jellyfin.Plugin.StreamHub.Models.WeeklyDigestResponse
        {
            NewInJellyfinForYou =
            [
                new Jellyfin.Plugin.StreamHub.Models.RecommendationItem
                {
                    ItemId = itemId,
                    Title = "Curated Dune",
                    MediaType = "movie",
                    Year = 2024,
                    Rating = 8.6,
                    PosterUrl = "https://image.tmdb.org/t/p/w500/dune.jpg",
                    Reason = "Passt zu deinen Sci-Fi-Favoriten"
                }
            ],
            NewEpisodesForYou =
            [
                new Jellyfin.Plugin.StreamHub.Models.CatchUpEpisodeItem
                {
                    SeriesTitle = "Severance",
                    NextEpisodeLabel = "S02E05",
                    NextEpisodeTitle = "Trojan's Horse",
                    Year = 2022,
                    Rating = 8.7,
                    PosterUrl = "https://image.tmdb.org/t/p/w500/sev.jpg",
                    MediaUrl = "https://jf.example.com/web/#/details?id=s1"
                }
            ]
        };

        var html = NewsletterHtmlBuilder.BuildHtml(
            movies,
            Array.Empty<NewsletterEntry>(),
            new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            "https://jf.example.com",
            maxDisplayedItems: 5,
            config: new PluginConfiguration { NewsletterLanguage = "de" },
            weeklyDigest: digest);

        var decoded = System.Net.WebUtility.HtmlDecode(html);
        var curatedIdx = decoded.IndexOf("Neu in Jellyfin — Für dich kuratiert", StringComparison.Ordinal);
        var catchUpIdx = decoded.IndexOf("Neue Folgen deiner Serien & Animes", StringComparison.Ordinal);
        Assert.True(curatedIdx >= 0, "Curated section should be rendered");
        Assert.True(catchUpIdx > curatedIdx, "Curated section should appear before new episodes");
        Assert.DoesNotContain("Weitere Neuzugänge", decoded);
        Assert.DoesNotContain("Static Movie", decoded);
        Assert.Contains($"https://jf.example.com/web/#/details?id={itemId:N}", html);
        Assert.Contains("https://image.tmdb.org/t/p/w500/dune.jpg", html);
        Assert.Contains("white-space:nowrap", html);
    }

    [Fact]
    public void SelfServiceHtml_UsesNativeJellyfinLoginOnly()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "Jellyfin.Plugin.StreamHub", "Web", "newsletterSelfService.html"));
        Assert.True(File.Exists(path), $"Expected SelfService HTML at {path}");
        var html = File.ReadAllText(path);

        Assert.DoesNotContain("id=\"loginForm\"", html);
        Assert.DoesNotContain("/Users/AuthenticateByName", html);
        Assert.Contains("/web/index.html#!/login.html", html);
    }
}
