using System;
using System.Collections.Generic;
using Jellyfin.Plugin.StreamHub.Services.Newsletter;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class NewsletterTests
{
    [Fact]
    public void BuildHtml_IncludesSourceBreakdownGermanDatesAndReleaseYears()
    {
        var movies = new List<NewsletterEntry>
        {
            new("m1", "Dune: Part Two", "Jellyfin", 2024, 8.6, new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc), "Sci-Fi epic", null, "https://jf/1"),
            new("m2", "Inception", "Emby", 2010, 8.8, new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc), "Dream heist", null, "https://jf/2")
        };
        var series = new List<NewsletterEntry>
        {
            new("s1", "Severance", "Emby", 2022, 8.7, new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc), "Lumon Industries", null, "https://jf/3")
        };

        var html = NewsletterHtmlBuilder.BuildHtml(
            movies,
            series,
            new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc),
            "https://jellyfin.example.com",
            12,
            new Jellyfin.Plugin.StreamHub.Configuration.PluginConfiguration { NewsletterLanguage = "de" });

        Assert.Contains("2 neue Filme", html);
        Assert.Contains("Jellyfin: 1 · Emby: 1", html);
        Assert.Contains("1 neue Serien", html);
        Assert.Contains("Jellyfin: 0 · Emby: 1", html);
        Assert.Contains("2024", html);
        Assert.Contains("2010", html);
        Assert.Contains("2022", html);
        Assert.Contains("04.12.2026", html);
        Assert.Contains("11.12.2026", html);
    }

    [Fact]
    public void GroupMovieFranchises_SummarizesCollectionWhenManyMovies()
    {
        var movies = new List<NewsletterEntry>();
        for (var i = 1; i <= 4; i++)
        {
            movies.Add(new NewsletterEntry($"hp{i}", $"Harry Potter {i}", "Emby", 2000 + i, 7.5 + i * 0.1, DateTime.UtcNow, "Magic", null, null, "Harry Potter Collection"));
        }
        var titles = new[] { "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliet" };
        foreach (var t in titles)
        {
            movies.Add(new NewsletterEntry(t, t, "Jellyfin", 2024, 7.0, DateTime.UtcNow, "Plot", null, null));
        }

        var grouped = NewsletterHtmlBuilder.GroupMovieFranchises(movies);
        Assert.Contains(grouped, g => g.Title.Contains("Harry Potter Collection-Reihe (4 Filme)", StringComparison.Ordinal));
        Assert.Equal(11, grouped.Count);
    }

    [Fact]
    public void BuildHtml_ShowsDynamicMultiSourceBadgesAndBreakdown()
    {
        var movies = new List<NewsletterEntry>
        {
            new("m1", "Movie A", "Blessed Media", 2024, 8.1, DateTime.UtcNow, "Plot A", null, null),
            new("m2", "Movie B", "VoidMedia", 2023, 7.9, DateTime.UtcNow, "Plot B", null, null),
            new("m3", "Movie C", "Local", 2025, 8.5, DateTime.UtcNow, "Plot C", null, null)
        };
        var series = new List<NewsletterEntry>
        {
            new("s1", "Series A", "Silo", 2024, 8.0, DateTime.UtcNow, "Plot S", null, null)
        };

        var html = NewsletterHtmlBuilder.BuildHtml(movies, series, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, "https://jf", 12);
        Assert.Contains("Blessed Media: 1", html);
        Assert.Contains("VoidMedia: 1", html);
        Assert.Contains("Local: 1", html);
        Assert.Contains("Silo: 1", html);
    }

    [Fact]
    public void AnimeGapFillService_CleansUpResolvedFillsAndProtectsEnDubUntilEngArrives()
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gapfill_" + Guid.NewGuid().ToString("N"));
        var seasonDir = System.IO.Path.Combine(temp, "Season 01");
        System.IO.Directory.CreateDirectory(seasonDir);
        try
        {
            var fillStrm = System.IO.Path.Combine(seasonDir, "Sasaki - S01E05 - Ep 5 [AnimeKai-Fill].strm");
            var dubStrm = System.IO.Path.Combine(seasonDir, "Sasaki - S01E01 - Ep 1 [AnimeKai-EN-Dub].strm");
            var primaryJpn = System.IO.Path.Combine(seasonDir, "Sasaki - S01E01.strm");
            var primaryJpnNfo = System.IO.Path.Combine(seasonDir, "Sasaki - S01E01.nfo");
            var primaryEp5 = System.IO.Path.Combine(seasonDir, "Sasaki - S01E05.strm");

            System.IO.File.WriteAllText(fillStrm, "http://consumet/5");
            System.IO.File.WriteAllText(dubStrm, "http://consumet/1?category=dub");
            System.IO.File.WriteAllText(primaryJpn, "http://emby/1");
            System.IO.File.WriteAllText(primaryJpnNfo, "<episodedetails><fileinfo><streamdetails><audio><language>jpn</language></audio></streamdetails></fileinfo></episodedetails>");
            System.IO.File.WriteAllText(primaryEp5, "http://emby/5");

            var (rf, rd) = Jellyfin.Plugin.StreamHub.Services.AnimeGapFillService.CleanupResolvedFills(temp);
            Assert.Equal(1, rf);
            Assert.Equal(0, rd);
            Assert.False(System.IO.File.Exists(fillStrm));
            Assert.True(System.IO.File.Exists(dubStrm));

            System.IO.File.WriteAllText(primaryJpnNfo, "<episodedetails><fileinfo><streamdetails><audio><language>eng</language></audio></streamdetails></fileinfo></episodedetails>");
            var (_, rd2) = Jellyfin.Plugin.StreamHub.Services.AnimeGapFillService.CleanupResolvedFills(temp);
            Assert.Equal(1, rd2);
            Assert.False(System.IO.File.Exists(dubStrm));
        }
        finally
        {
            System.IO.Directory.Delete(temp, recursive: true);
        }
    }
}
