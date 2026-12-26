using Jellyfin.Plugin.StreamHub.Services.Newsletter;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class LibraryBadgeResolverTests
{
    [Fact]
    public void DefaultRules_MapSerienAndFilme_KeepOthersExact()
    {
        Assert.Equal("Jellyfin", LibraryBadgeResolver.ResolveBadge("Serien"));
        Assert.Equal("Jellyfin", LibraryBadgeResolver.ResolveBadge("filme"));
        Assert.Equal("Anime", LibraryBadgeResolver.ResolveBadge("Anime"));
        Assert.Equal("Dokus", LibraryBadgeResolver.ResolveBadge("Dokus"));
        Assert.Equal("4K Filme", LibraryBadgeResolver.ResolveBadge("4K Filme"));
    }

    [Fact]
    public void CustomRules_SupportArrowAndSemicolonAndEmptySpec()
    {
        const string spec = "Serien -> TV; Anime=Crunchy";
        Assert.Equal("TV", LibraryBadgeResolver.ResolveBadge("serien", spec));
        Assert.Equal("Crunchy", LibraryBadgeResolver.ResolveBadge("Anime", spec));
        Assert.Equal("Filme", LibraryBadgeResolver.ResolveBadge("Filme", spec));
        Assert.Empty(LibraryBadgeResolver.ParseRules(string.Empty));
        Assert.Equal("Serien", LibraryBadgeResolver.ResolveBadge("Serien", string.Empty));
    }

    [Fact]
    public void BlankLibrary_UsesFallback()
    {
        Assert.Equal("Jellyfin", LibraryBadgeResolver.ResolveBadge("   "));
        Assert.Equal("Library", LibraryBadgeResolver.ResolveBadge(null, fallbackWhenUnknown: "Library"));
    }
}
