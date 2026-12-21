using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Jellyfin.Plugin.StreamHub.Features.AiSearch.Search;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests.Streaming;

public class PerformanceOptimizationTests
{
    private sealed class FailingHttpHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new HttpRequestException("Connection refused");
        }
    }

    private sealed class SimpleFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task EmbeddingsClient_TripsCircuitBreakerAfterThreeUnreachableFailures()
    {
        EmbeddingsClient.ResetCircuitBreaker();
        try
        {
            var handler = new FailingHttpHandler();
            var client = new EmbeddingsClient(new SimpleFactory(handler));
            var target = new EmbeddingsTarget("http://127.0.0.1:19999/v1/embeddings", "key", "model", 5);

            for (var i = 0; i < 3; i++)
            {
                var act = () => client.EmbedAsync(target, ["ping"], TestContext.Current.CancellationToken);
                await act.Should().ThrowAsync<EmbeddingsException>();
            }

            EmbeddingsClient.IsCircuitOpen.Should().BeTrue();
            var callsBefore = handler.Calls;
            var fastFail = () => client.EmbedAsync(target, ["ping"], TestContext.Current.CancellationToken);
            await fastFail.Should().ThrowAsync<EmbeddingsException>().WithMessage("*circuit breaker*");
            handler.Calls.Should().Be(callsBefore);
        }
        finally
        {
            EmbeddingsClient.ResetCircuitBreaker();
        }
    }

    [Fact]
    public void ConsumetLibraryHygieneHelper_SkipsRepeatedRunsWithinCooldown()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "sh-hygiene-" + Guid.NewGuid().ToString("N"));
        var seasonDir = Path.Combine(tempRoot, "TestShow", "Season 01");
        Directory.CreateDirectory(seasonDir);
        try
        {
            ConsumetLibraryHygieneHelper.ResetHygieneCooldownForTests();
            File.WriteAllText(Path.Combine(seasonDir, "TestShow - S01E01 - [Japanese (Sub)].strm"), "https://a.example/1.m3u8");
            File.WriteAllText(Path.Combine(seasonDir, "TestShow - S01E01 - [English (Dub)].strm"), "https://a.example/2.m3u8");

            var first = ConsumetLibraryHygieneHelper.DeduplicateSeasonAndMovieStrms([tempRoot], [], false, NullLogger.Instance);
            first.Should().BeGreaterThan(0);

            File.WriteAllText(Path.Combine(seasonDir, "TestShow - S01E01 - [English (Dub)].strm"), "https://a.example/2.m3u8");
            var second = ConsumetLibraryHygieneHelper.DeduplicateSeasonAndMovieStrms([tempRoot], [], false, NullLogger.Instance);
            second.Should().Be(0);
        }
        finally
        {
            ConsumetLibraryHygieneHelper.ResetHygieneCooldownForTests();
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
