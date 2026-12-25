using System;
using System.IO;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class ExclusionAndSlugTests
{
    [Fact]
    public void ParseExcludedTokens_PreservesCommaTitlesWhenSemicolonOrNewlineUsed()
    {
        var semi = ConsumetLibraryHygieneHelper.ParseExcludedTokens("Love, Victor; ONE PIECE (2023); MM!");
        semi.Should().Equal("Love, Victor", "ONE PIECE (2023)", "MM!");

        var newline = ConsumetLibraryHygieneHelper.ParseExcludedTokens("Love, Victor\n#blackAF\r\nGTO");
        newline.Should().Equal("Love, Victor", "#blackAF", "GTO");

        var csv = ConsumetLibraryHygieneHelper.ParseExcludedTokens("elf-17, megazone-23, golgo-13");
        csv.Should().Equal("elf-17", "megazone-23", "golgo-13");
    }

    [Theory]
    [InlineData("Love, Victor", "Love, Victor", true)]
    [InlineData("Love, Victor", "Love Victor (2020)", true)]
    [InlineData("Love, Victor", "love-victor", true)]
    [InlineData("ONE PIECE (2023)", "One Piece (2023)", true)]
    [InlineData("ONE PIECE (2023)", "ONE PIECE (2023) [tmdbid-111110]", true)]
    [InlineData("ONE PIECE (2023)", "One Piece", false)]
    [InlineData("Nineteen 19", "nineteen-19-10032", true)]
    [InlineData("Golgo 13", "Golgo 13 (2008)", true)]
    [InlineData("Megazone 23", "megazone-23", true)]
    [InlineData("Elf 17", "elf-17", true)]
    [InlineData("Sci-Fi Harry", "Sci Fi Harry (2000)", true)]
    [InlineData("Tokyo Revengers", "tokyo-revengers-15585", true)]
    [InlineData("Tokyo ESP", "Tokyo ESP (2014)", true)]
    [InlineData("MM!", "MM!", true)]
    [InlineData("MM!", "MM! (2010)", true)]
    [InlineData("MM!", "mm-1234", true)]
    [InlineData("GTO", "GTO", true)]
    [InlineData("GTO", "GTO: Great Teacher Onizuka", true)]
    [InlineData("50m2", "50m2 (2021)", true)]
    [InlineData("#blackAF", "#blackAF", true)]
    [InlineData("#blackAF", "blackAF (2020)", true)]
    [InlineData("O11CE", "O11CE (2017)", true)]
    [InlineData("MM!", "Summer Time Rendering", false)]
    [InlineData("MM!", "Immortal King", false)]
    [InlineData("GTO", "Washington", false)]
    [InlineData("GTO", "Krypton", false)]
    [InlineData("50m2", "50m200", false)]
    [InlineData("nana", "Banana Fish", false)]
    public void IsExcludedMatch_HandlesSpecialTokensAndAvoidsShortTokenFalsePositives(
        string excludedEntry,
        string candidate,
        bool expected)
    {
        var tokens = ConsumetLibraryHygieneHelper.ParseExcludedTokens(excludedEntry + ";");
        ConsumetLibraryHygieneHelper.IsExcludedMatch(tokens, candidate).Should().Be(expected);
    }

    [Fact]
    public void PruneExcludedShows_DeletesMatchingFoldersAndPreservesOthersAndStaticFanEdits()
    {
        var root = Path.Combine(Path.GetTempPath(), $"streamhub_prune_excl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var loveVictor = Directory.CreateDirectory(Path.Combine(root, "Love, Victor (2020)")).FullName;
            var mm = Directory.CreateDirectory(Path.Combine(root, "MM! (2010)")).FullName;
            var blackAf = Directory.CreateDirectory(Path.Combine(root, "#blackAF")).FullName;
            var naruto = Directory.CreateDirectory(Path.Combine(root, "Naruto")).FullName;
            var narutoKai = Directory.CreateDirectory(Path.Combine(root, "Naruto Kai")).FullName;
            var summerTime = Directory.CreateDirectory(Path.Combine(root, "Summer Time Rendering")).FullName;
            var frieren = Directory.CreateDirectory(Path.Combine(root, "Frieren")).FullName;

            var excludedList = "Love, Victor; MM!; #blackAF; Naruto";
            var removed = ConsumetLibraryHygieneHelper.PruneExcludedShows(new[] { root }, excludedList, NullLogger.Instance);

            removed.Should().Be(4);
            Directory.Exists(loveVictor).Should().BeFalse();
            Directory.Exists(mm).Should().BeFalse();
            Directory.Exists(blackAf).Should().BeFalse();
            Directory.Exists(naruto).Should().BeFalse();

            Directory.Exists(narutoKai).Should().BeTrue("static Fan-Edits are preserved unless explicitly matched");
            Directory.Exists(summerTime).Should().BeTrue("MM! must not false-positive on Summer");
            Directory.Exists(frieren).Should().BeTrue();

            var explicitRemoved = ConsumetLibraryHygieneHelper.PruneExcludedShows(new[] { root }, "Naruto Kai", NullLogger.Instance);
            explicitRemoved.Should().Be(1);
            Directory.Exists(narutoKai).Should().BeFalse("explicitly excluded static Fan-Edit should be pruned");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("fatestay-night-unlimited-blade-works-12345", "Fate/stay night unlimited blade works")]
    [InlineData("fatestay-night-unlimited-blade-works-b0061", "Fate/stay night unlimited blade works")]
    [InlineData("Fatestay Night Unlimited Blade Works", "Fate/stay Night Unlimited Blade Works")]
    [InlineData("steinsgate-0", "Steins;Gate 0")]
    [InlineData("rezero-starting-life-in-another-world-212", "Re:Zero starting life in another world")]
    [InlineData("dgrayman-hallow", "D.Gray-man hallow")]
    [InlineData("D.Gray-man", "D.Gray-man")]
    public void NormalizeSlugOrTitleForLookup_NormalizesKnownSlashAndPunctuationSlugs(string input, string expected)
    {
        ConsumetMetadataEnricher.NormalizeSlugOrTitleForLookup(input).Should().Be(expected);
    }
}
