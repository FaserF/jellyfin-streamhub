using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public sealed class DirectMkvAndSpecialsTests
{
    [Fact]
    public void BuildFfmpegArgs_PipeMode_IncludesReconnectTimeoutsAndSkipsSubtitles()
    {
        var ticket = new Playback(
            "t1",
            "http://127.0.0.1:8096/StreamHub/Internal/Stream/t1/master.m3u8",
            "sec1",
            new[] { "http://127.0.0.1:8096/StreamHub/Internal/Stream/t1/sub/0.vtt?key=k" });
        var dubTicket = new Playback(
            "t2",
            "http://127.0.0.1:8096/StreamHub/Internal/Stream/t2/master.m3u8",
            "sec2",
            Array.Empty<string>());
        var resolved = new ResolvedVideo(
            new Uri("https://example.com/master.m3u8"),
            "1080p",
            new Dictionary<string, string>(),
            false,
            Hls: true,
            Subtitles: new[] { new Subtitle("English", "eng", new Uri("https://example.com/en.vtt")) });

        var pipeArgs = DirectMkvCacheHelper.BuildFfmpegArgs(ticket, resolved, dubTicket, preferEng: false, audioLang: "jpn", "pipe:1", isPipe: true);
        var diskArgs = DirectMkvCacheHelper.BuildFfmpegArgs(ticket, resolved, dubTicket, preferEng: false, audioLang: "jpn", "/tmp/out.mkv.part", isPipe: false);

        pipeArgs.Should().Contain("-rw_timeout");
        pipeArgs.Should().Contain("15000000");
        pipeArgs.Should().Contain("-reconnect_on_network_error");
        pipeArgs.Should().Contain("-m3u8_hold_counters");
        pipeArgs.Should().Contain("2");
        pipeArgs.Should().NotContain("-reconnect_on_http_error");
        pipeArgs.Should().Contain("-avoid_negative_ts");
        pipeArgs.Should().Contain("make_zero");
        pipeArgs.Should().Contain("-start_at_zero");
        pipeArgs.Should().NotContain(a => a.Contains("sub/0.vtt", StringComparison.OrdinalIgnoreCase));
        pipeArgs[^1].Should().Be("pipe:1");

        var mp4Ticket = new Playback("t3", "http://127.0.0.1:8096/StreamHub/Internal/Stream/t3", "sec3", Array.Empty<string>());
        var mp4Resolved = resolved with { Url = new Uri("https://example.com/video.mp4"), Hls = false };
        var mp4Args = DirectMkvCacheHelper.BuildFfmpegArgs(mp4Ticket, mp4Resolved, dubTicket: null, preferEng: false, audioLang: "jpn", "pipe:1", isPipe: true);
        mp4Args.Should().Contain("-reconnect_on_http_error");
        mp4Args.Should().Contain("429,500,502,503,504");

        pipeArgs.Should().NotContain("-y");
        diskArgs.Should().Contain("-y");
        diskArgs.Should().Contain(a => a.Contains("sub/0.vtt", StringComparison.OrdinalIgnoreCase));
        diskArgs.Should().Contain("-c:s");
        diskArgs.Should().Contain("srt");
        diskArgs[^1].Should().Be("/tmp/out.mkv.part");
    }

    [Fact]
    public async Task SyncLibrarySeasonZeroSpecialsAsync_LinksMushokuSpecialWithoutNfo()
    {
        var seriesId = Guid.NewGuid();
        var s01e01 = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 1,
            IndexNumber = 1,
            Name = "Jobless Reincarnation",
            PremiereDate = new DateTime(2021, 1, 11, 0, 0, 0, DateTimeKind.Utc),
            Path = "/data/animekai/tv/Mushoku tensei/Season 01/ep1.strm"
        };
        var s02e01 = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 2,
            IndexNumber = 1,
            Name = "The Brokenhearted Mage",
            PremiereDate = new DateTime(2023, 7, 3, 0, 0, 0, DateTimeKind.Utc),
            Path = "/data/animekai/tv/Mushoku tensei/Season 02/ep1.strm"
        };
        var special = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 0,
            IndexNumber = 2,
            Name = "Eris the Goblin Slayer",
            PremiereDate = new DateTime(2022, 3, 16, 0, 0, 0, DateTimeKind.Utc),
            Path = "/data/animekai/tv/Mushoku tensei/Season 00/eris.strm"
        };
        var fanEditSpecial = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 0,
            IndexNumber = 100,
            Name = "[Arc 01] Fan Edit",
            PremiereDate = new DateTime(2022, 3, 16, 0, 0, 0, DateTimeKind.Utc),
            Path = "/data/animekai/tv/Mushoku tensei/Season 00/arc1.strm"
        };

        var libMock = new Mock<ILibraryManager>();
        libMock.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns(new List<BaseItem> { s01e01, s02e01, special, fanEditSpecial });
        libMock.Setup(l => l.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var updated = await AnimeInlineSpecialsLinker.SyncLibrarySeasonZeroSpecialsAsync(
            libMock.Object,
            NullLogger.Instance,
            CancellationToken.None);

        updated.Should().Be(1);
        special.AirsBeforeSeasonNumber.Should().Be(2);
        special.AirsBeforeEpisodeNumber.Should().Be(1);
        special.AirsAfterSeasonNumber.Should().BeNull();
        fanEditSpecial.AirsBeforeSeasonNumber.Should().BeNull();
        fanEditSpecial.AirsAfterSeasonNumber.Should().BeNull();
        libMock.Verify(
            l => l.UpdateItemAsync(special, It.IsAny<BaseItem>(), ItemUpdateType.MetadataEdit, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public void EvaluateDualAudioSync_DetectsIntroDurationMismatchAndPreventsDesync()
    {
        var engMismatch = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 1420.0, dubDurationSec: 1423.5, preferEng: true);
        engMismatch.UseDubVideo.Should().BeTrue();
        engMismatch.IncludeAltAudio.Should().BeFalse();

        var subMismatch = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 1420.0, dubDurationSec: 1423.5, preferEng: false);
        subMismatch.UseDubVideo.Should().BeFalse();
        subMismatch.IncludeAltAudio.Should().BeFalse();

        var synced = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 1420.0, dubDurationSec: 1420.4, preferEng: true);
        synced.UseDubVideo.Should().BeFalse();
        synced.IncludeAltAudio.Should().BeTrue();

        var unknownEng = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: null, dubDurationSec: 1423.5, preferEng: true);
        unknownEng.UseDubVideo.Should().BeTrue();
        unknownEng.IncludeAltAudio.Should().BeFalse();

        var borderline = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 1420.0, dubDurationSec: 1420.6, preferEng: true);
        borderline.UseDubVideo.Should().BeTrue();
        borderline.IncludeAltAudio.Should().BeFalse();
    }

    [Fact]
    public void ShortDecoyStreamGuard_RejectsPromoClipsAndAcceptsValidEpisodes()
    {
        // Real-world Scooped Up by an S-Rank Adventurer decoy clip (14.80s from animeheaven)
        DirectMkvCacheHelper.IsDurationValidForContent(14.80, expectedDurationSeconds: 1440).Should().BeFalse();
        DirectMkvCacheHelper.IsDurationValidForContent(14.80, expectedDurationSeconds: null).Should().BeFalse();
        DirectMkvCacheHelper.IsDurationValidForContent(6.0, expectedDurationSeconds: null).Should().BeFalse();
        DirectMkvCacheHelper.IsDurationValidForContent(90.0, expectedDurationSeconds: 1440).Should().BeFalse();
        DirectMkvCacheHelper.IsDurationValidForContent(300.0, expectedDurationSeconds: null, isMovie: true).Should().BeFalse();

        // Valid full episodes, TV_SHORT, and unknown pre-remux duration
        DirectMkvCacheHelper.IsDurationValidForContent(1420.0, expectedDurationSeconds: 1440).Should().BeTrue();
        DirectMkvCacheHelper.IsDurationValidForContent(180.0, expectedDurationSeconds: 180).Should().BeTrue();
        DirectMkvCacheHelper.IsDurationValidForContent(null, expectedDurationSeconds: 1440).Should().BeTrue();

        // Decoy dub must never hijack a valid sub
        var decoyDub = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 1420.0, dubDurationSec: 14.80, preferEng: true, expectedDurationSeconds: 1440);
        decoyDub.UseDubVideo.Should().BeFalse();
        decoyDub.IncludeAltAudio.Should().BeFalse();

        // Decoy sub with valid dub switches cleanly to dub-only
        var decoySub = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 14.80, dubDurationSec: 1420.0, preferEng: false, expectedDurationSeconds: 1440);
        decoySub.UseDubVideo.Should().BeTrue();
        decoySub.IncludeAltAudio.Should().BeFalse();

        // Probe parser extracts stream duration even when format duration is N/A
        const string probeOutput = "[STREAM]\ncodec_type=video\nduration=14.800000\n[/STREAM]\n[FORMAT]\nduration=N/A\n[/FORMAT]\n";
        DirectMkvCacheHelper.ParseProbeDurationSeconds(probeOutput).Should().BeApproximately(14.8, 0.01);
        DirectMkvCacheHelper.ParseProbeDurationSeconds("14.80\n").Should().BeApproximately(14.8, 0.01);
    }

    [Fact]
    public void EvaluateDualAudioSync_NeverHijacksWorkingSubWithUnprobedDeadDub()
    {
        var deadDubValidSub = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: 1420.0, dubDurationSec: null, preferEng: true, expectedDurationSeconds: 1440);
        deadDubValidSub.UseDubVideo.Should().BeFalse();
        deadDubValidSub.IncludeAltAudio.Should().BeFalse();

        var bothUnprobed = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: null, dubDurationSec: null, preferEng: true, expectedDurationSeconds: 1440);
        bothUnprobed.UseDubVideo.Should().BeFalse();
        bothUnprobed.IncludeAltAudio.Should().BeFalse();

        var validDubUnprobedSub = DirectMkvCacheHelper.EvaluateDualAudioSync(subDurationSec: null, dubDurationSec: 1420.0, preferEng: true, expectedDurationSeconds: 1440);
        validDubUnprobedSub.UseDubVideo.Should().BeTrue();
        validDubUnprobedSub.IncludeAltAudio.Should().BeFalse();

        var massiveErr = new string('x', 5000);
        var truncated = DirectMkvCacheHelper.TruncateStderr(massiveErr, 1500);
        truncated.Length.Should().BeLessThan(1600);
        truncated.Should().Contain("truncated");
    }

    [Fact]
    public void ParseDirectAnimeParams_ExtractsAniListIdAndEpisode()
    {
        var (id, ep) = DirectStrmMigrationService.ParseDirectAnimeParams("https://example.com/StreamHub/DirectStream/anime?aniListId=146065&ep=11&exp=999&sig=abc");
        id.Should().Be(146065);
        ep.Should().Be(11m);
    }

    [Fact]
    public void BuildFfmpegArgs_DubOnlyMode_UsesDubTicketAsPrimaryVideoAndAudioAndSkipsSubSubs()
    {
        var subTicket = new Playback("t1", "http://127.0.0.1:8096/sub/master.m3u8", "sec-sub", new[] { "http://127.0.0.1:8096/sub/0.vtt" });
        var dubTicket = new Playback("t2", "http://127.0.0.1:8096/dub/master.m3u8", "sec-dub", Array.Empty<string>());
        var resolved = new ResolvedVideo(
            new Uri("https://example.com/sub.m3u8"),
            "1080p",
            new Dictionary<string, string>(),
            false,
            Hls: true,
            Subtitles: new[] { new Subtitle("English", "eng", new Uri("https://example.com/en.vtt")) });

        var args = DirectMkvCacheHelper.BuildFfmpegArgs(
            subTicket,
            resolved,
            dubTicket,
            preferEng: true,
            audioLang: "jpn",
            "/tmp/out.mkv.part",
            isPipe: false,
            useDubVideo: true,
            includeAltAudio: false);

        args.Should().Contain("http://127.0.0.1:8096/dub/master.m3u8");
        args.Should().NotContain("http://127.0.0.1:8096/sub/master.m3u8");
        args.Should().NotContain(a => a.Contains("sub/0.vtt", StringComparison.OrdinalIgnoreCase));
        args.Should().Contain("language=eng");
    }

    [Fact]
    public void ConsumetLibraryHygiene_MatchesNormalizedExclusionsAndCollapsesDuplicates()
    {
        var excluded = new[] { "Take Us Home", "lupin" };
        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsExcludedMatch(excluded, "take-us-home").Should().BeTrue();
        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsExcludedMatch(excluded, "Lupin III: Part 6").Should().BeTrue();
        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsExcludedMatch(excluded, "Mushoku Tensei").Should().BeFalse();

        var cfg = new Jellyfin.Plugin.StreamHub.Configuration.PluginConfiguration();
        cfg.EnableMultiVersionFiles.Should().BeFalse();
        cfg.EnableCloudStreamChannel.Should().BeFalse();

        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsWatchPlayable(null).Should().BeFalse();
        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsWatchPlayable(new Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetWatchResponse { Sources = new() }).Should().BeFalse();
        Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
            .IsWatchPlayable(new Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetWatchResponse
            {
                Sources = new() { new() { Url = "https://example.com/master.m3u8", IsM3U8 = true } }
            }).Should().BeTrue();

        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "streamhub_hygiene_" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            var dub = System.IO.Path.Combine(tempDir, "SteinsGate - S01E01 - Prologue - [English (Dub)].strm");
            var sub = System.IO.Path.Combine(tempDir, "SteinsGate - S01E01 - Prologue - [Japanese (Sub)].strm");
            System.IO.File.WriteAllText(dub, "https://example.com/AnimeKai/Stream/consumet/zoro/ep1.mkv?category=dub");
            System.IO.File.WriteAllText(sub, "https://example.com/AnimeKai/Stream/consumet/zoro/ep1.mkv?category=sub");

            var removed = Jellyfin.Plugin.StreamHub.Providers.Consumet.ConsumetLibraryHygieneHelper
                .CollapseDuplicateStrmsInDir(tempDir, isSeasonDir: true);

            removed.Should().Be(2);
            var remaining = System.IO.Directory.GetFiles(tempDir, "*.strm");
            remaining.Should().HaveCount(1);
            remaining[0].Should().EndWith("SteinsGate - S01E01 - Prologue.strm");
            System.IO.File.ReadAllText(remaining[0]).Should().Be("https://example.com/AnimeKai/Stream/consumet/zoro/ep1.mkv");
        }
        finally
        {
            System.IO.Directory.Delete(tempDir, recursive: true);
        }
    }
}
