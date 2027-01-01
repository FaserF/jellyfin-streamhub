using System.Net;
using System.Text;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Controllers;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public sealed class DirectStreamDubAndNfoTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    [Fact]
    public void BuildAnimeCacheKey_IsolatesSubFallbackFromDubKey()
    {
        DirectStreamController.BuildAnimeCacheKey(161992, "2", preferEng: false, hasEngDub: false)
            .Should().Be("anime_161992_2_sub_v2");
        DirectStreamController.BuildAnimeCacheKey(161992, "2", preferEng: true, hasEngDub: true)
            .Should().Be("anime_161992_2_dub_v2");
        DirectStreamController.BuildAnimeCacheKey(161992, "2", preferEng: true, hasEngDub: false)
            .Should().Be("anime_161992_2_sub_fallback_v2");
    }

    [Fact]
    public void IsProbeByteRange_DetectsOnlySmallInitialRanges()
    {
        DirectStreamController.IsProbeByteRange("bytes=0-1").Should().BeTrue();
        DirectStreamController.IsProbeByteRange("bytes=0-1023").Should().BeTrue();
        DirectStreamController.IsProbeByteRange("bytes=0-4095").Should().BeTrue();
        DirectStreamController.IsProbeByteRange("bytes=0-").Should().BeFalse();
        DirectStreamController.IsProbeByteRange("bytes=0-65535").Should().BeFalse();
        DirectStreamController.IsProbeByteRange("bytes=1024-2048").Should().BeFalse();
        DirectStreamController.IsProbeByteRange(null).Should().BeFalse();
    }

    [Fact]
    public void FailedAtOnce_TripsVideoHealthBreakerImmediately()
    {
        var health = new VideoHealth();
        health.Usable("zoko").Should().BeTrue();
        health.FailedAtOnce("zoko", new HttpRequestException("502", null, HttpStatusCode.BadGateway), CancellationToken.None);
        health.Usable("zoko").Should().BeFalse();
    }

    [Fact]
    public async Task PreflightHlsFirstSegmentAsync_FailsFastOn403Segment()
    {
        using var client = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith(".m3u8", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("#EXTM3U\n#EXTINF:6.0,\nseg0.ts\n", Encoding.UTF8, "application/vnd.apple.mpegurl")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }));

        var ticket = new Playback("id1", "https://cdn.example/master.m3u8", "ua", []);
        var ok = await DirectMkvCacheHelper.PreflightHlsFirstSegmentAsync(ticket, NullLogger.Instance, CancellationToken.None, client);
        ok.Should().BeFalse();
    }

    [Fact]
    public async Task PreflightHlsFirstSegmentAsync_SucceedsOn206Segment()
    {
        using var client = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith(".m3u8", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("#EXTM3U\n#EXTINF:6.0,\nseg0.ts\n", Encoding.UTF8, "application/vnd.apple.mpegurl")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([0x47, 0x40, 0x00, 0x10])
            };
        }));

        var ticket = new Playback("id2", "https://cdn.example/master.m3u8", "ua", []);
        var ok = await DirectMkvCacheHelper.PreflightHlsFirstSegmentAsync(ticket, NullLogger.Instance, CancellationToken.None, client);
        ok.Should().BeTrue();
    }

    [Fact]
    public void EpisodeNfoRepair_FlagsPlaceholderAndStripsHybridTitle()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"streamhub-nfo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var placeholderPath = Path.Combine(tempDir, "Show - S01E01.nfo");
            File.WriteAllText(placeholderPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <episodedetails>
                  <title>Episode 1</title>
                  <showtitle>Test Show</showtitle>
                  <season>1</season>
                  <episode>1</episode>
                </episodedetails>
                """);
            ConsumetLibraryHygieneHelper.IsBrokenEpisodeNfo(placeholderPath).Should().BeTrue();

            var hybridPath = Path.Combine(tempDir, "Show - S01E02.nfo");
            File.WriteAllText(hybridPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <episodedetails>
                  <plot>A real episode summary long enough to be valid metadata for Jellyfin.</plot>
                  <title>Episode 2</title>
                  <originaltitle>テスト</originaltitle>
                  <tmdbid>123456</tmdbid>
                  <season>1</season>
                  <episode>2</episode>
                </episodedetails>
                """);
            ConsumetLibraryHygieneHelper.IsBrokenEpisodeNfo(hybridPath).Should().BeFalse();
            ConsumetLibraryHygieneHelper.StripPlaceholderTitleIfHybridNfo(hybridPath, NullLogger.Instance).Should().BeTrue();

            var updated = File.ReadAllText(hybridPath);
            updated.Should().NotContain("<title>Episode 2</title>");
            updated.Should().Contain("<tmdbid>123456</tmdbid>");
            updated.Should().Contain("<originaltitle>テスト</originaltitle>");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
