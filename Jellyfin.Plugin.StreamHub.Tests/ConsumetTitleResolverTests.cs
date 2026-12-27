using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class ConsumetTitleResolverTests
{
    [Theory]
    [InlineData("薬屋のひとりごと", true)]
    [InlineData("フリーレン", true)]
    [InlineData("The Apothecary Diaries", false)]
    [InlineData("Die Tagebücher der Apothekerin", false)]
    [InlineData("Übermäßige Stärke", false)]
    [InlineData("", false)]
    public void ContainsJapaneseScript_DetectsCjkAndAllowsLatinAndGerman(string text, bool expected)
    {
        Assert.Equal(expected, ConsumetTitleResolver.ContainsJapaneseScript(text));
    }

    [Fact]
    public void SelectPreferredTitle_PrefersEnglishOverRomajiAndJapanese()
    {
        var result = ConsumetTitleResolver.SelectPreferredTitle(
            canonicalFolderTitle: null,
            localizedTmdbTitle: null,
            anilistEnglish: "The Apothecary Diaries",
            jikanEnglish: null,
            parentEnglish: null,
            romaji: "Kusuriya no Hitorigoto",
            fallback: "薬屋のひとりごと");

        Assert.Equal("The Apothecary Diaries", result);
    }

    [Fact]
    public void SelectPreferredTitle_FallsBackToJikanAndParentWhenAniListEnglishMissing()
    {
        var fromJikan = ConsumetTitleResolver.SelectPreferredTitle(
            canonicalFolderTitle: null,
            localizedTmdbTitle: null,
            anilistEnglish: "Kusuriya no Hitorigoto",
            jikanEnglish: "The Apothecary Diaries",
            parentEnglish: null,
            romaji: "Kusuriya no Hitorigoto",
            fallback: "Kusuriya no hitorigoto");
        Assert.Equal("The Apothecary Diaries", fromJikan);

        var fromParent = ConsumetTitleResolver.SelectPreferredTitle(
            canonicalFolderTitle: null,
            localizedTmdbTitle: null,
            anilistEnglish: null,
            jikanEnglish: null,
            parentEnglish: "The Apothecary Diaries",
            romaji: "Kusuriya no Hitorigoto",
            fallback: "Kusuriya no hitorigoto");
        Assert.Equal("The Apothecary Diaries", fromParent);
    }

    [Fact]
    public void SelectPreferredTitle_PrefersCanonicalFolderTitleAndStripsYear()
    {
        var result = ConsumetTitleResolver.SelectPreferredTitle(
            canonicalFolderTitle: "The Apothecary Diaries (2023)",
            localizedTmdbTitle: "Die Tagebücher der Apothekerin",
            anilistEnglish: "The Apothecary Diaries",
            jikanEnglish: null,
            parentEnglish: null,
            romaji: "Kusuriya no Hitorigoto",
            fallback: "Kusuriya no hitorigoto");

        Assert.Equal("The Apothecary Diaries", result);
    }

    [Fact]
    public void AnimeSeasonMapper_UsesEnglishEnrichedTitleWhenRawTitleIsRomaji()
    {
        var enriched = new EnrichedSeriesMeta(
            Title: "The Apothecary Diaries",
            OriginalTitle: "Kusuriya no Hitorigoto",
            Plot: string.Empty,
            Studio: null,
            Rating: null,
            Genres: [],
            PosterUrl: null,
            BannerUrl: null,
            ImdbId: null,
            TmdbId: "220542",
            TvdbId: null,
            Episodes: new Dictionary<int, EnrichedEpisodeMeta>(),
            IsMovie: false,
            Format: "TV",
            ParentSeriesTitle: null,
            SequelNumber: null,
            MalId: 54492,
            Year: 2023,
            RuntimeMinutes: 24);

        var (title, _, _, _) = AnimeSeasonMapper.ResolveDynamicMapping(
            "Kusuriya no hitorigoto",
            "kusuriya-no-hitorigoto-3rd-season-1898",
            enriched,
            existingTvRoots: null);

        Assert.Equal("The Apothecary Diaries", title);
    }

    [Theory]
    [InlineData("Kusuriya no hitorigoto", true)]
    [InlineData("Tensei kizoku kantei skill de nariagaru", true)]
    [InlineData("Aharen san wa hakarenai", true)]
    [InlineData("The Apothecary Diaries", false)]
    [InlineData("Ningen Fushin: Adventurers Who Don't Believe in Humanity Will Save the World", false)]
    public void LooksLikeRomaji_DetectsCommonRomajiAnimeTitles(string title, bool expected)
    {
        Assert.Equal(expected, ConsumetTitleResolver.LooksLikeRomaji(title, null));
    }

    [Fact]
    public void SelectPreferredTitle_RespectsConfiguredLanguage()
    {
        Assert.Equal(
            "The Apothecary Diaries",
            ConsumetTitleResolver.SelectPreferredTitle(
                null, "Die Tagebücher der Apothekerin", "The Apothecary Diaries", null, null, "Kusuriya no Hitorigoto", "fallback", "en", "薬屋のひとりごと"));
        Assert.Equal(
            "Die Tagebücher der Apothekerin",
            ConsumetTitleResolver.SelectPreferredTitle(
                null, "Die Tagebücher der Apothekerin", "The Apothecary Diaries", null, null, "Kusuriya no Hitorigoto", "fallback", "de", "薬屋のひとりごと"));
        Assert.Equal(
            "Kusuriya no Hitorigoto",
            ConsumetTitleResolver.SelectPreferredTitle(
                null, "Die Tagebücher der Apothekerin", "The Apothecary Diaries", null, null, "Kusuriya no Hitorigoto", "fallback", "romaji", "薬屋のひとりごと"));
        Assert.Equal(
            "薬屋のひとりごと",
            ConsumetTitleResolver.SelectPreferredTitle(
                null, "Die Tagebücher der Apothekerin", "The Apothecary Diaries", null, null, "Kusuriya no Hitorigoto", "fallback", "native", "薬屋のひとりごと"));
    }
}
