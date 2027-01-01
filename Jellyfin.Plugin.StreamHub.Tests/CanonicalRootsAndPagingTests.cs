using FluentAssertions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class CanonicalRootsAndPagingTests
{
    [Fact]
    public void DeduplicateCanonicalPaths_CollapsesSymlinkToSameTarget()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"streamhub-canon-{Guid.NewGuid():N}");
        var realDir = Path.Combine(tempRoot, "merged", "tv");
        var linkDir = Path.Combine(tempRoot, "tv");
        Directory.CreateDirectory(realDir);
        try
        {
            Directory.CreateSymbolicLink(linkDir, realDir);

            var deduped = CanonicalTvRootHelper.DeduplicateCanonicalPaths([realDir, linkDir, realDir + "/"]);

            deduped.Should().ContainSingle();
            deduped[0].Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(realDir)));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void GetItemsPaged_PaginatesAcrossMultiplePagesAndSetsLightweightDto()
    {
        var all = Enumerable.Range(0, 5)
            .Select(i => (BaseItem)new Series { Id = Guid.NewGuid(), Name = $"Series {i}" })
            .ToList();

        var seenQueries = new List<(int? Start, int? Limit, bool TotalCount, bool HasDto)>();
        var libMock = new Mock<ILibraryManager>();
        libMock.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns((InternalItemsQuery q) =>
            {
                seenQueries.Add((q.StartIndex, q.Limit, q.EnableTotalRecordCount, q.DtoOptions != null));
                return all.Skip(q.StartIndex ?? 0).Take(q.Limit ?? all.Count).ToList();
            });

        var result = LibraryQueryHelper.GetItemsPaged(
            libMock.Object,
            new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series] },
            pageSize: 2);

        result.Select(i => i.Id).Should().Equal(all.Select(i => i.Id));
        seenQueries.Should().HaveCount(3);
        seenQueries.Should().OnlyContain(q => !q.TotalCount && q.HasDto && q.Limit == 2);
        seenQueries.Select(q => q.Start).Should().Equal(0, 2, 4);
    }

    [Fact]
    public void GetItemsPaged_StopsCleanlyWhenMockIgnoresOffset()
    {
        var fixedPage = Enumerable.Range(0, 3)
            .Select(i => (BaseItem)new Series { Id = Guid.NewGuid(), Name = $"S{i}" })
            .ToList();

        var calls = 0;
        var libMock = new Mock<ILibraryManager>();
        libMock.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns(() =>
            {
                calls++;
                return fixedPage;
            });

        var result = LibraryQueryHelper.GetItemsPaged(libMock.Object, new InternalItemsQuery(), pageSize: 2);

        result.Should().HaveCount(3);
        calls.Should().Be(2);
    }
}
