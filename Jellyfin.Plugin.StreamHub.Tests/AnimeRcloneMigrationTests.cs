using System.Collections.Generic;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class AnimeRcloneMigrationTests
{
    [Fact]
    public void IsAnime_DetectsAnimeGenreAndRejectsLiveAction()
    {
        Assert.True(AnimeQualityComparer.IsAnime(new[] { "Action", "Anime" }));
        Assert.True(AnimeQualityComparer.IsAnime(new[] { "Animation" }, nfoContent: "<genre>Anime</genre>"));
        Assert.True(AnimeQualityComparer.IsAnime(new[] { "Drama" }, hasAnimeProviderId: true));
        Assert.False(AnimeQualityComparer.IsAnime(new[] { "Drama", "Sci-Fi" }));
        Assert.False(AnimeQualityComparer.IsAnime(new[] { "Animation", "Action" }));
    }

    [Fact]
    public void CompareWithAnimeKai_Enforces5TierAnimeLanguagePriorityAndStrmWins()
    {
        var profile4k = AnimeQualityComparer.InspectQuality("Movie.2019.2160p.UHD.BluRay.Remux.DTS-HD.MA.mkv", 25_000_000_000);
        var (d4k, w4k) = AnimeQualityComparer.CompareWithAnimeKai(profile4k, true, true, true);
        Assert.Equal(MigrationDecision.WarnBetterQuality, d4k);
        Assert.Contains("2160p", w4k);
        Assert.Contains("Remux", w4k);

        // DE does NOT automatically beat EN+JA (tier 5) or EN (tier 4)
        var profileGerman = AnimeQualityComparer.InspectQuality("Show.S01E01.1080p.GERMAN.DL.WEB-DL.mkv", 1_200_000_000);
        var (dGerVsEnJa, wGerVsEnJa) = AnimeQualityComparer.CompareWithAnimeKai(profileGerman, true, animeKaiHasSub: true, animeKaiHasDub: true);
        Assert.Equal(MigrationDecision.Eligible, dGerVsEnJa);
        Assert.Null(wGerVsEnJa);

        var (dGerVsEn, wGerVsEn) = AnimeQualityComparer.CompareWithAnimeKai(profileGerman, true, animeKaiHasSub: false, animeKaiHasDub: true);
        Assert.Equal(MigrationDecision.Eligible, dGerVsEn);
        Assert.Null(wGerVsEn);

        // DE DOES beat JA+Sub only (tier 1)
        var (dGerVsSub, wGerVsSub) = AnimeQualityComparer.CompareWithAnimeKai(profileGerman, true, animeKaiHasSub: true, animeKaiHasDub: false);
        Assert.Equal(MigrationDecision.WarnBetterQuality, dGerVsSub);
        Assert.Contains("German tier", wGerVsSub);

        // Explicit 5-tier ladder verification
        Assert.Equal(5, AnimeQualityComparer.ComputeAnimeLanguageTier(["en", "ja"], hasSubtitles: true));
        Assert.Equal(4, AnimeQualityComparer.ComputeAnimeLanguageTier(["en"], hasSubtitles: true));
        Assert.Equal(3, AnimeQualityComparer.ComputeAnimeLanguageTier(["de", "ja"], hasSubtitles: true));
        Assert.Equal(2, AnimeQualityComparer.ComputeAnimeLanguageTier(["de"], hasSubtitles: true));
        Assert.Equal(1, AnimeQualityComparer.ComputeAnimeLanguageTier(["ja"], hasSubtitles: true));
        Assert.Equal(0, AnimeQualityComparer.ComputeAnimeLanguageTier([], hasSubtitles: false));
    }

    [Fact]
    public void CompareWithAnimeKai_FlagsMissingDubWhenLocalHasEnglishAudio()
    {
        var streams = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Height = 1080 },
            new() { Type = MediaStreamType.Audio, Language = "jpn", Codec = "aac" },
            new() { Type = MediaStreamType.Audio, Language = "eng", Codec = "aac" }
        };
        var profile = AnimeQualityComparer.InspectQuality("86.S01E10.1080p.WEB-DL.mkv", 1_500_000_000, streams);

        var (dNoDub, wNoDub) = AnimeQualityComparer.CompareWithAnimeKai(profile, true, animeKaiHasSub: true, animeKaiHasDub: false);
        Assert.Equal(MigrationDecision.WarnBetterQuality, dNoDub);
        Assert.Contains("English", wNoDub);

        var (dWithDub, wWithDub) = AnimeQualityComparer.CompareWithAnimeKai(profile, true, animeKaiHasSub: true, animeKaiHasDub: true);
        Assert.Equal(MigrationDecision.Eligible, dWithDub);
        Assert.Null(wWithDub);
    }

    [Fact]
    public void CompareWithAnimeKai_ReturnsNotFoundWhenNoEpisodeMatch()
    {
        var profile = AnimeQualityComparer.InspectQuality("Unknown.S01E01.1080p.WEB-DL.mkv", 900_000_000);
        var (decision, reason) = AnimeQualityComparer.CompareWithAnimeKai(profile, false, true, true);
        Assert.Equal(MigrationDecision.NotFound, decision);
        Assert.NotNull(reason);
    }
}
