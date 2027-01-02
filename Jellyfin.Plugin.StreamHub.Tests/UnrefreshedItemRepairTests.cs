using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class UnrefreshedItemRepairTests
{
    [Fact]
    public async Task RefreshUnrefreshedContainersAsync_ShouldRefreshUnrefreshedSeriesSeasonsMoviesAndSkipRefreshedOrExternal()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-unref-{Path.GetRandomFileName()}");
        var seriesDir = Path.Combine(tmpDir, "Show");
        var seasonDir = Path.Combine(seriesDir, "Season 01");
        var movieFile = Path.Combine(tmpDir, "Movie.strm");
        Directory.CreateDirectory(seasonDir);
        File.WriteAllText(movieFile, "http://127.0.0.1/movie");

        try
        {
            var series = new Series { Id = Guid.NewGuid(), Name = "Show", Path = seriesDir, DateLastRefreshed = DateTime.MinValue };
            var season = new Season { Id = Guid.NewGuid(), Name = "Season 1", Path = seasonDir, DateLastRefreshed = DateTime.MinValue };
            var movie = new Movie { Id = Guid.NewGuid(), Name = "Movie", Path = movieFile, DateLastRefreshed = DateTime.MinValue };
            var alreadyRefreshed = new Series { Id = Guid.NewGuid(), Name = "Fresh", Path = seriesDir, DateLastRefreshed = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) };
            var locked = new Series { Id = Guid.NewGuid(), Name = "Locked", Path = seriesDir, IsLocked = true, DateLastRefreshed = DateTime.MinValue };
            var external = new Series { Id = Guid.NewGuid(), Name = "Emby", Path = "/data/emby/profiles/x/tv/EmbyShow", DateLastRefreshed = DateTime.MinValue };

            var library = new Mock<ILibraryManager>();
            library.Setup(l => l.GetVirtualFolders()).Returns(new List<MediaBrowser.Model.Entities.VirtualFolderInfo>());
            library.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>()))
                .Returns(new List<BaseItem> { movie, locked, external, alreadyRefreshed, season, series });

            var refreshedIds = new List<Guid>();
            var provider = new Mock<IProviderManager>();
            provider.Setup(p => p.RefreshSingleItem(It.IsAny<BaseItem>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
                .Callback<BaseItem, MetadataRefreshOptions, CancellationToken>((item, _, _) =>
                {
                    lock (refreshedIds)
                    {
                        refreshedIds.Add(item.Id);
                    }
                })
                .ReturnsAsync(ItemUpdateType.MetadataEdit);

            var count = await UnrefreshedItemRepairHelper.RefreshUnrefreshedContainersAsync(
                library.Object,
                provider.Object,
                new Mock<IDirectoryService>().Object,
                NullLogger.Instance,
                CancellationToken.None);

            count.Should().Be(3);
            refreshedIds.Should().BeEquivalentTo(new[] { series.Id, season.Id, movie.Id });
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task RefreshUnrefreshedContainersAsync_ShouldRespectMaxRefreshesCap()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"streamhub-unref-cap-{Path.GetRandomFileName()}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var items = new List<BaseItem>
            {
                new Series { Id = Guid.NewGuid(), Name = "A", Path = tmpDir, DateLastRefreshed = DateTime.MinValue },
                new Series { Id = Guid.NewGuid(), Name = "B", Path = tmpDir, DateLastRefreshed = DateTime.MinValue },
                new Series { Id = Guid.NewGuid(), Name = "C", Path = tmpDir, DateLastRefreshed = DateTime.MinValue }
            };

            var library = new Mock<ILibraryManager>();
            library.Setup(l => l.GetVirtualFolders()).Returns(new List<MediaBrowser.Model.Entities.VirtualFolderInfo>());
            library.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(items);

            var provider = new Mock<IProviderManager>();
            provider.Setup(p => p.RefreshSingleItem(It.IsAny<BaseItem>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ItemUpdateType.MetadataEdit);

            var count = await UnrefreshedItemRepairHelper.RefreshUnrefreshedContainersAsync(
                library.Object,
                provider.Object,
                new Mock<IDirectoryService>().Object,
                NullLogger.Instance,
                CancellationToken.None,
                maxRefreshes: 2);

            count.Should().Be(2);
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }
}
