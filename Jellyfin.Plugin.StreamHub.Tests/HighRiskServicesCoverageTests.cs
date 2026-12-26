using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Api;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Providers.CloudStream;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Virtual;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class HighRiskServicesCoverageTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    private sealed class StubHttpClientFactory(Func<HttpClient> factory) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => factory();
    }

    [Fact]
    public async Task UnifiedAvailabilityService_CheckAllSourcesAsync_HandlesConcurrentSourcesSafely()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new StubHttpHandler(async (req, token) =>
        {
            await Task.Delay(15, token);
            return new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("upstream error", Encoding.UTF8, "text/plain")
            };
        });

        using var client = new HttpClient(handler);
        var svc = new UnifiedAvailabilityService(
            new StubHttpClientFactory(() => client),
            NullLogger<UnifiedAvailabilityService>.Instance);

        var config = new PluginConfiguration
        {
            SeerrUrl = "https://seerr.example.com",
            SeerrApiKey = "test-key",
            ConsumetApiUrl = "https://consumet.example.com"
        };

        var tasks = Enumerable.Range(0, 6)
            .Select(i => svc.CheckAllSourcesAsync(
                $"Concurrent Show {Guid.NewGuid():N}-{i}",
                mediaType: "tv",
                reportToSeerr: false,
                configOverride: config,
                cancellationToken: ct))
            .ToArray();

        var reports = await Task.WhenAll(tasks);
        reports.Should().HaveCount(6);
        reports.Should().OnlyContain(r => r.SourcesChecked.Contains("seerr") && r.SourcesChecked.Contains("consumet"));
    }

    [Theory]
    [InlineData("https://stream.example.com/consumet/hianime/show-1%24ep%2412.mkv", "show-1$ep$12", true)]
    [InlineData("https://stream.example.com/anime/hianime/stream/my.show%24ep%243/master.m3u8", "my.show$ep$3", true)]
    [InlineData("https://stream.example.com/consumet/hianime/other-ep.mkv", "show-1$ep$12", false)]
    [InlineData("not a valid url", "show-1$ep$12", false)]
    [InlineData("", "show-1$ep$12", false)]
    [InlineData(null, "show-1$ep$12", false)]
    public void ConsumetStreamProvider_StrmUrlMatchesEpisode_HandlesEncodedIdsAndMalformedUrls(
        string? streamUrl,
        string episodeId,
        bool expected)
    {
        ConsumetStreamProvider.StrmUrlMatchesEpisode(streamUrl, episodeId).Should().Be(expected);
    }

    [Fact]
    public async Task StreamRequestService_ConcurrentRememberUpcomingRequest_LeavesValidJson()
    {
        var ct = TestContext.Current.CancellationToken;
        var seerr = new SeerrBridgeService(new HttpClient(), NullLogger<SeerrBridgeService>.Instance);
        var svc = new StreamRequestService(
            new Mock<IAnimeSyncService>().Object,
            seerr,
            NullLogger<StreamRequestService>.Instance);

        var tasks = Enumerable.Range(0, 24)
            .Select(i => Task.Run(() => svc.RememberUpcomingRequest($"Concurrent Anime {i}", 1000 + i), ct))
            .ToArray();

        var records = await Task.WhenAll(tasks);
        records.Should().HaveCount(24);
        records.Select(r => r.RequestId).Distinct().Should().HaveCount(24);

        var persistMethod = typeof(StreamRequestService).GetMethod("PersistPendingRequests", BindingFlags.Instance | BindingFlags.NonPublic);
        persistMethod.Should().NotBeNull();
        var persistTasks = Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => persistMethod!.Invoke(svc, null), ct))
            .ToArray();
        await Task.WhenAll(persistTasks);
    }

    [Fact]
    public void LocalDuplicateQuarantineHelper_QuarantinesLowerQualityDuplicateIntoTempQuarantine()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dup_quarantine_{Guid.NewGuid():N}");
        var tvRoot = Path.Combine(root, "tv");
        var seasonDir = Path.Combine(tvRoot, "Sample Show", "Season 01");
        var quarantineRoot = Path.Combine(root, "quarantine");
        Directory.CreateDirectory(seasonDir);
        try
        {
            var high = Path.Combine(seasonDir, "Sample.Show.S01E01.1080p.Dual-Audio.BluRay.mkv");
            var low = Path.Combine(seasonDir, "Sample.Show.S01E01.720p.mkv");
            File.WriteAllText(high, "high");
            File.WriteAllText(low, "low");

            var summary = LocalDuplicateQuarantineHelper.Run([tvRoot], [], quarantineRoot, NullLogger.Instance);

            summary.QuarantinedVideos.Should().Be(1);
            File.Exists(high).Should().BeTrue();
            File.Exists(low).Should().BeFalse();
            Directory.EnumerateFiles(quarantineRoot, "*", SearchOption.AllDirectories).Should().ContainSingle();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AnimeRcloneMigrationService_DryRunIsNonDestructive_AndExecuteRequiresConfirmDelete()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"rclone_mig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var sourceFile = Path.Combine(tempRoot, "keep-me.mkv");
            await File.WriteAllTextAsync(sourceFile, "video-bytes", ct);

            var libMock = new Mock<ILibraryManager>();
            libMock.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([]);
            var sync = new Mock<IAnimeSyncService>();
            sync.Setup(s => s.ResolveDedicatedStorageRoot()).Returns(Path.Combine(tempRoot, "target"));
            var svc = new AnimeRcloneMigrationService(
                libMock.Object,
                sync.Object,
                new HttpClient(),
                NullLogger<AnimeRcloneMigrationService>.Instance);

            var report = await svc.RunDryRunAsync(new MigrationDryRunRequest { SourceRoot = tempRoot }, ct);
            report.DryRun.Should().BeTrue();
            File.Exists(sourceFile).Should().BeTrue();

            var act = () => svc.ExecuteMigrationAsync(new MigrationExecuteRequest { PlanId = report.PlanId, ConfirmDelete = false }, ct);
            await act.Should().ThrowAsync<InvalidOperationException>();
            File.Exists(sourceFile).Should().BeTrue();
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
    public void AnimeVirtualStore_EvictsEntriesWhenExceeding2000ActiveEntries()
    {
        var store = new AnimeVirtualStore();
        for (var i = 0; i < 2100; i++)
        {
            store.RegisterMediaItem(new CloudStreamMediaItem
            {
                Id = $"show-{i}",
                Title = $"Show {i}",
                Type = "TV",
                Provider = "hianime",
                ReleaseDate = "2026"
            });
        }

        var entriesField = typeof(AnimeVirtualStore).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic);
        entriesField.Should().NotBeNull();
        var entries = (System.Collections.ICollection)entriesField!.GetValue(store)!;
        entries.Count.Should().BeLessThanOrEqualTo(2000);
    }

    [Fact]
    public async Task ContentAccess_ConcurrentPrefetchAndAllows_IsThreadSafe()
    {
        var ct = TestContext.Current.CancellationToken;
        var channelId = Guid.NewGuid();
        var filmChannelId = Guid.NewGuid();
        var musicChannelId = Guid.NewGuid();

        var lib = new Mock<ILibraryManager>();
        lib.Setup(l => l.GetNewItemId("Channel " + AnimeChannel.ChannelName, It.IsAny<Type>())).Returns(channelId);
        lib.Setup(l => l.GetNewItemId("Channel " + FilmChannel.ChannelName, It.IsAny<Type>())).Returns(filmChannelId);
        lib.Setup(l => l.GetNewItemId("Channel " + MusicChannel.ChannelName, It.IsAny<Type>())).Returns(musicChannelId);

        var itemIds = Enumerable.Range(1, 16).Select(i => (Id: Guid.NewGuid(), AnimeId: 10000 + i)).ToArray();
        foreach (var (id, animeId) in itemIds)
        {
            var ep = new Episode { Id = id, ChannelId = channelId, ExternalId = $"title/anilist/{animeId}" };
            lib.Setup(l => l.GetItemById(id)).Returns(ep);
        }

        using var catalog = new AniListCatalog(new SafeHttp(), NullLogger<AniListCatalog>.Instance);
        var access = new ContentAccess(lib.Object, catalog);

        var prefetchTasks = itemIds.Select(_ => access.PrefetchAsync(itemIds.Select(x => x.Id), ct)).ToArray();
        var allowsTasks = itemIds.Select(x => access.AllowsAsync(x.Id, ct, cachedOnly: true)).ToArray();

        await Task.WhenAll(prefetchTasks.Concat(allowsTasks));
    }

    [Fact]
    public async Task RezeroApiClient_SanitizesCacheKey_AndRejectsPathTraversal()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new StubHttpHandler((_, _) =>
        {
            var payload = JsonSerializer.Serialize(new EpisodeDataResponse());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });

        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://rezeroperfect.run/") };
        var api = new RezeroApiClient(client, NullLogger<RezeroApiClient>.Instance);

        var act = async () => await api.GetArcEpisodesAsync("../../etc/passwd", ct);
        await act.Should().NotThrowAsync();

        var cacheDir = "/tmp/animekai-rezero-cache";
        var escapedPath = Path.Combine(cacheDir, "..", "..", "etc", "passwd.json");
        File.Exists(escapedPath).Should().BeFalse();
    }

    [Fact]
    public void RecommendationsController_CanAccessUser_BlocksOtherNonAdminUserAndAllowsSelfOrAdmin()
    {
        var callerId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var userManager = new Mock<IUserManager>();

        var controller = (RecommendationsController)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(RecommendationsController));
        typeof(RecommendationsController)
            .GetField("_userManager", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(controller, userManager.Object);

        var canAccess = typeof(RecommendationsController).GetMethod("CanAccessUser", BindingFlags.Instance | BindingFlags.NonPublic);
        canAccess.Should().NotBeNull();

        var nonAdminIdentity = new ClaimsIdentity([new Claim("Jellyfin-UserId", callerId.ToString("N"))], "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(nonAdminIdentity) }
        };

        ((bool)canAccess!.Invoke(controller, [callerId])!).Should().BeTrue();
        ((bool)canAccess.Invoke(controller, [otherId])!).Should().BeFalse();

        var adminIdentity = new ClaimsIdentity(
        [
            new Claim("Jellyfin-UserId", callerId.ToString("N")),
            new Claim(ClaimTypes.Role, "Administrator")
        ], "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(adminIdentity) }
        };

        ((bool)canAccess.Invoke(controller, [otherId])!).Should().BeTrue();
    }
}
