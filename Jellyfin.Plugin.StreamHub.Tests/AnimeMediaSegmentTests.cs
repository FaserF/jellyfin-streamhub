using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaSegments;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class AnimeMediaSegmentTests
{
    private sealed class DelegatingHandlerStub(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    private static MediaSegmentDto Seg(Guid itemId, MediaSegmentType type, double startSec, double endSec) => new()
    {
        ItemId = itemId,
        Type = type,
        StartTicks = TimeSpan.FromSeconds(startSec).Ticks,
        EndTicks = TimeSpan.FromSeconds(endSec).Ticks
    };

    [Fact]
    public void NormalizeSegments_ExtendsTrailingOutroOverEnCredits_21sGap()
    {
        var id = Guid.NewGuid();
        var raw = new[]
        {
            Seg(id, MediaSegmentType.Intro, 26, 115),
            Seg(id, MediaSegmentType.Outro, 1327, 1416)
        };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id,
            raw,
            TimeSpan.FromSeconds(1437).Ticks,
            extendOutroToEof: true,
            maxTailExtensionSeconds: 90);

        result.Should().HaveCount(2);
        var outro = result.Single(s => s.Type == MediaSegmentType.Outro);
        TimeSpan.FromTicks(outro.EndTicks).TotalSeconds.Should().BeApproximately(1437, 0.01);
    }

    [Fact]
    public void NormalizeSegments_ExtendsTrailingOutroOverDubCredits_80sGap()
    {
        var id = Guid.NewGuid();
        var raw = new[] { Seg(id, MediaSegmentType.Outro, 1300, 1385) };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1465).Ticks, extendOutroToEof: true, maxTailExtensionSeconds: 90);

        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1465, 0.01);
    }

    [Fact]
    public void NormalizeSegments_DoesNotExtendOutro_WhenGapExceedsThreshold()
    {
        var id = Guid.NewGuid();
        var raw = new[] { Seg(id, MediaSegmentType.Outro, 1250, 1340) };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1465).Ticks, extendOutroToEof: true, maxTailExtensionSeconds: 90);

        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1340, 0.01);
    }

    [Fact]
    public void NormalizeSegments_DoesNotExtendOutro_WhenPreviewFollows()
    {
        var id = Guid.NewGuid();
        var raw = new[]
        {
            Seg(id, MediaSegmentType.Outro, 1320, 1410),
            Seg(id, MediaSegmentType.Preview, 1415, 1435)
        };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1437).Ticks, extendOutroToEof: true, maxTailExtensionSeconds: 90);

        var outro = result.Single(s => s.Type == MediaSegmentType.Outro);
        TimeSpan.FromTicks(outro.EndTicks).TotalSeconds.Should().BeApproximately(1410, 0.01);
    }

    [Fact]
    public void NormalizeSegments_DoesNotExtendOutro_WhenDisabled()
    {
        var id = Guid.NewGuid();
        var raw = new[] { Seg(id, MediaSegmentType.Outro, 1327, 1416) };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1437).Ticks, extendOutroToEof: false, maxTailExtensionSeconds: 90);

        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1416, 0.01);
    }

    [Fact]
    public void NormalizeSegments_TrimsRecapOverlap_ClampsAndFiltersDegenerate()
    {
        var id = Guid.NewGuid();
        var raw = new[]
        {
            Seg(id, MediaSegmentType.Recap, 0, 100),
            Seg(id, MediaSegmentType.Intro, 85, 175),
            Seg(id, MediaSegmentType.Intro, 90, 176), // duplicate overlapping intro
            Seg(id, MediaSegmentType.Outro, 1400, 1402), // < 3s degenerate
            Seg(id, MediaSegmentType.Outro, 1350, 1500) // exceeds runtime
        };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1440).Ticks, extendOutroToEof: true, maxTailExtensionSeconds: 90);

        result.Should().HaveCount(3);
        var recap = result.Single(s => s.Type == MediaSegmentType.Recap);
        TimeSpan.FromTicks(recap.EndTicks).TotalSeconds.Should().BeApproximately(85, 0.01);

        var intro = result.Single(s => s.Type == MediaSegmentType.Intro);
        TimeSpan.FromTicks(intro.StartTicks).TotalSeconds.Should().BeApproximately(85, 0.01);
        TimeSpan.FromTicks(intro.EndTicks).TotalSeconds.Should().BeApproximately(176, 0.01);

        var outro = result.Single(s => s.Type == MediaSegmentType.Outro);
        TimeSpan.FromTicks(outro.EndTicks).TotalSeconds.Should().BeApproximately(1440, 0.01);
    }

    [Fact]
    public void AreDummyChapters_DetectsGermanAndEnglishFiveMinDummies_AndPreservesRealChapters()
    {
        var germanDummies = new[]
        {
            new ChapterInfo { Name = "Kapitel 1", StartPositionTicks = 0 },
            new ChapterInfo { Name = "Kapitel 2", StartPositionTicks = TimeSpan.FromSeconds(300).Ticks },
            new ChapterInfo { Name = "Kapitel 3", StartPositionTicks = TimeSpan.FromSeconds(600).Ticks },
            new ChapterInfo { Name = "Kapitel 4", StartPositionTicks = TimeSpan.FromSeconds(900).Ticks }
        };
        AnimeSegmentNormalizationHelper.AreDummyChapters(germanDummies).Should().BeTrue();

        var englishDummies = new[]
        {
            new ChapterInfo { Name = "Chapter 1", StartPositionTicks = 0 },
            new ChapterInfo { Name = "Chapter 2", StartPositionTicks = TimeSpan.FromSeconds(301).Ticks },
            new ChapterInfo { Name = "Chapter 3", StartPositionTicks = TimeSpan.FromSeconds(600).Ticks }
        };
        AnimeSegmentNormalizationHelper.AreDummyChapters(englishDummies).Should().BeTrue();

        var realChapters = new[]
        {
            new ChapterInfo { Name = "Prologue", StartPositionTicks = 0 },
            new ChapterInfo { Name = "OP", StartPositionTicks = TimeSpan.FromSeconds(85).Ticks },
            new ChapterInfo { Name = "Part A", StartPositionTicks = TimeSpan.FromSeconds(175).Ticks }
        };
        AnimeSegmentNormalizationHelper.AreDummyChapters(realChapters).Should().BeFalse();

        AnimeSegmentNormalizationHelper.AreDummyChapters(Array.Empty<ChapterInfo>()).Should().BeTrue();
    }

    [Fact]
    public void BuildChapters_ClampsBelowEof_EnforcesSpacing_AndAddsAfterCreditsWhenAppropriate()
    {
        var id = Guid.NewGuid();
        var segments = new[]
        {
            Seg(id, MediaSegmentType.Intro, 26, 115),
            Seg(id, MediaSegmentType.Outro, 1327, 1416)
        };

        var chapters = AnimeSegmentNormalizationHelper.BuildChapters(segments, TimeSpan.FromSeconds(1437).Ticks);
        chapters.Select(c => c.Name).Should().Equal("Prologue", "Opening / Intro", "Episode", "Ending / Outro", "After Credits");
        chapters.All(c => c.StartPositionTicks < TimeSpan.FromSeconds(1436).Ticks).Should().BeTrue();

        // Tight gap (< 5s) must drop duplicate chapter
        var tightSegs = new[]
        {
            Seg(id, MediaSegmentType.Intro, 2, 92),
            Seg(id, MediaSegmentType.Outro, 94, 1437)
        };
        var tightChapters = AnimeSegmentNormalizationHelper.BuildChapters(tightSegs, TimeSpan.FromSeconds(1437).Ticks);
        for (var i = 1; i < tightChapters.Count; i++)
        {
            (tightChapters[i].StartPositionTicks - tightChapters[i - 1].StartPositionTicks)
                .Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(5).Ticks);
        }
    }

    [Fact]
    public void NeedsRefresh_FlagsMissingSegmentsAndUnextendedOutro()
    {
        var id = Guid.NewGuid();
        var dur = TimeSpan.FromSeconds(1437).Ticks;

        AnimeSegmentNormalizationHelper.NeedsRefresh(Array.Empty<MediaSegmentDto>(), dur).Should().BeTrue();
        AnimeSegmentNormalizationHelper.NeedsRefresh(new[] { Seg(id, MediaSegmentType.Intro, 26, 115) }, dur).Should().BeTrue();

        var unextended = new[]
        {
            Seg(id, MediaSegmentType.Intro, 26, 115),
            Seg(id, MediaSegmentType.Outro, 1327, 1416)
        };
        AnimeSegmentNormalizationHelper.NeedsRefresh(unextended, dur, extendOutroToEof: true, maxTailExtensionSeconds: 90).Should().BeTrue();
        AnimeSegmentNormalizationHelper.NeedsRefresh(unextended, dur, extendOutroToEof: false, maxTailExtensionSeconds: 90).Should().BeFalse();

        var extended = new[]
        {
            Seg(id, MediaSegmentType.Intro, 26, 115),
            Seg(id, MediaSegmentType.Outro, 1327, 1437)
        };
        AnimeSegmentNormalizationHelper.NeedsRefresh(extended, dur, extendOutroToEof: true, maxTailExtensionSeconds: 90).Should().BeFalse();
    }

    [Fact]
    public async Task FetchWatchMetadataAsync_MergesDubAndSubCategories()
    {
        var requestedUrls = new List<string>();
        var client = new HttpClient(new DelegatingHandlerStub(req =>
        {
            var url = req.RequestUri!.ToString();
            requestedUrls.Add(url);
            var body = url.Contains("category=dub", StringComparison.OrdinalIgnoreCase)
                ? """{"sources":[],"durationSeconds":1437,"intro":{"start":26,"end":115},"outro":null}"""
                : """{"sources":[],"durationSeconds":1437,"intro":null,"outro":{"start":1327,"end":1416}}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }));

        var watch = await ConsumetMetadataEnricher.FetchWatchMetadataAsync(
            client,
            "https://example.invalid/AnimeKai/Stream/consumet/hianime/999001.mkv",
            "http://consumet-proxy:3000",
            NullLogger.Instance,
            TestContext.Current.CancellationToken,
            preferredAudio: "dub");

        watch.Should().NotBeNull();
        watch!.DurationSeconds.Should().Be(1437);
        watch.Intro.Should().NotBeNull();
        watch.Intro!.Start.Should().Be(26);
        watch.Outro.Should().NotBeNull();
        watch.Outro!.Start.Should().Be(1327);
        requestedUrls.Should().Contain(u => u.Contains("category=dub"));
        requestedUrls.Should().Contain(u => u.Contains("category=sub"));
    }

    [Fact]
    public async Task AniSkipService_FallsBackToEpisodeLengthZero_WhenExactLengthNotFound()
    {
        var urls = new List<string>();
        var client = new HttpClient(new DelegatingHandlerStub(req =>
        {
            var url = req.RequestUri!.ToString();
            urls.Add(url);
            var body = url.Contains("episodeLength=1437", StringComparison.Ordinal)
                ? """{"found":false,"results":[]}"""
                : """{"found":true,"results":[{"skipType":"op","interval":{"startTime":10,"endTime":100}},{"skipType":"op","interval":{"startTime":11,"endTime":101}},{"skipType":"ed","interval":{"startTime":1320,"endTime":1321}},{"skipType":"ed","interval":{"startTime":1320,"endTime":1410}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }));

        var svc = new AniSkipService(client, NullLogger<AniSkipService>.Instance);
        var segs = await svc.GetSkipTimesAsync(777001, 1, TestContext.Current.CancellationToken, episodeLengthSeconds: 1437.2);

        urls.Should().HaveCount(2);
        urls[0].Should().Contain("episodeLength=1437");
        urls[1].Should().Contain("episodeLength=0");
        segs.Should().HaveCount(2);
        segs[0].SkipType.Should().Be("op");
        segs[0].StartTime.Should().Be(10); // deduplicated first valid OP
        segs[1].SkipType.Should().Be("ed");
        segs[1].EndTime.Should().Be(1410); // skipped degenerate < 3s ED
    }

    [Fact]
    public void NormalizeSegments_ShortTrailingOutro_DisabledByDefaultLeavesPreviewIntact()
    {
        var id = Guid.NewGuid();
        var raw = new[]
        {
            Seg(id, MediaSegmentType.Outro, 1320, 1416),
            Seg(id, MediaSegmentType.Preview, 1416, 1420)
        };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1420).Ticks, extendOutroToEof: true, maxTailExtensionSeconds: 90);

        result.Should().HaveCount(2);
        result.Should().ContainSingle(s => s.Type == MediaSegmentType.Preview);
        TimeSpan.FromTicks(result.Single(s => s.Type == MediaSegmentType.Outro).EndTicks).TotalSeconds.Should().BeApproximately(1416, 0.01);
    }

    [Fact]
    public void NormalizeSegments_ShortTrailingOutro_AbsorbsFiveSecondPreviewAfterOutro()
    {
        var id = Guid.NewGuid();
        var raw = new[]
        {
            Seg(id, MediaSegmentType.Outro, 1320, 1415),
            Seg(id, MediaSegmentType.Preview, 1415, 1420)
        };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1420).Ticks, extendOutroToEof: false, maxTailExtensionSeconds: 0,
            treatShortTrailingAsOutro: true, shortTrailingMaxSeconds: 5);

        result.Should().HaveCount(1);
        result[0].Type.Should().Be(MediaSegmentType.Outro);
        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1420, 0.01);
    }

    [Fact]
    public void ApplyShortTrailingOutroRule_AbsorbsShortPostOutroPreviewFromOtherProviders()
    {
        var id = Guid.NewGuid();
        var segments = new[]
        {
            Seg(id, MediaSegmentType.Outro, 1320, 1414.7),
            Seg(id, MediaSegmentType.Preview, 1414.7, 1416.1)
        };

        var result = AnimeSegmentNormalizationHelper.ApplyShortTrailingOutroRule(
            id, segments, TimeSpan.FromSeconds(1416.1).Ticks, maxSeconds: 5);

        result.Should().HaveCount(1);
        result[0].Type.Should().Be(MediaSegmentType.Outro);
        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1416.1, 0.01);
    }

    [Fact]
    public void NormalizeSegments_ShortTrailingOutro_ExtendsUnlabeledShortTailWhenEofExtensionDisabled()
    {
        var id = Guid.NewGuid();
        var raw = new[] { Seg(id, MediaSegmentType.Outro, 1320, 1415.8) };

        var result = AnimeSegmentNormalizationHelper.NormalizeSegments(
            id, raw, TimeSpan.FromSeconds(1420).Ticks, extendOutroToEof: false, maxTailExtensionSeconds: 90,
            treatShortTrailingAsOutro: true, shortTrailingMaxSeconds: 5);

        result.Should().HaveCount(1);
        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1420, 0.01);
    }

    [Fact]
    public void ApplyShortTrailingOutroRule_ConvertsStandaloneShortTrailingPreviewToOutro()
    {
        var id = Guid.NewGuid();
        var segments = new[] { Seg(id, MediaSegmentType.Preview, 1415, 1420) };

        var result = AnimeSegmentNormalizationHelper.ApplyShortTrailingOutroRule(
            id, segments, TimeSpan.FromSeconds(1420).Ticks, maxSeconds: 5);

        result.Should().HaveCount(1);
        result[0].Type.Should().Be(MediaSegmentType.Outro);
        TimeSpan.FromTicks(result[0].StartTicks).TotalSeconds.Should().BeApproximately(1415, 0.01);
        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(1420, 0.01);
    }

    [Fact]
    public void ApplyShortTrailingOutroRule_AppendsOutroForShortTailAfterLongPreview()
    {
        var id = Guid.NewGuid();
        var segments = new[] { Seg(id, MediaSegmentType.Preview, 1401, 1416) };

        var result = AnimeSegmentNormalizationHelper.ApplyShortTrailingOutroRule(
            id, segments, TimeSpan.FromSeconds(1420).Ticks, maxSeconds: 5);

        result.Should().HaveCount(2);
        result[0].Type.Should().Be(MediaSegmentType.Preview);
        result[1].Type.Should().Be(MediaSegmentType.Outro);
        TimeSpan.FromTicks(result[1].StartTicks).TotalSeconds.Should().BeApproximately(1416, 0.01);
        TimeSpan.FromTicks(result[1].EndTicks).TotalSeconds.Should().BeApproximately(1420, 0.01);
    }

    [Fact]
    public void ApplyShortTrailingOutroRule_LeavesIntroOnlyEpisodeUnchanged()
    {
        var id = Guid.NewGuid();
        var segments = new[] { Seg(id, MediaSegmentType.Intro, 20, 110) };

        var result = AnimeSegmentNormalizationHelper.ApplyShortTrailingOutroRule(
            id, segments, TimeSpan.FromSeconds(1420).Ticks, maxSeconds: 5);

        result.Should().HaveCount(1);
        result[0].Type.Should().Be(MediaSegmentType.Intro);
        TimeSpan.FromTicks(result[0].EndTicks).TotalSeconds.Should().BeApproximately(110, 0.01);
    }

    [Fact]
    public void NeedsRefresh_FlagsUnabsorbedShortTrailingPreviewWhenOptInEnabled()
    {
        var id = Guid.NewGuid();
        var dur = TimeSpan.FromSeconds(1420).Ticks;
        var existing = new[]
        {
            Seg(id, MediaSegmentType.Intro, 20, 110),
            Seg(id, MediaSegmentType.Outro, 1320, 1416),
            Seg(id, MediaSegmentType.Preview, 1416, 1420)
        };

        AnimeSegmentNormalizationHelper.NeedsRefresh(
            existing, dur, extendOutroToEof: true, maxTailExtensionSeconds: 90,
            treatShortTrailingAsOutro: false, shortTrailingMaxSeconds: 5).Should().BeFalse();

        AnimeSegmentNormalizationHelper.NeedsRefresh(
            existing, dur, extendOutroToEof: true, maxTailExtensionSeconds: 90,
            treatShortTrailingAsOutro: true, shortTrailingMaxSeconds: 5).Should().BeTrue();
    }
}
