using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Features.AiSearch.Search;

/// <summary>
/// Minimal client for the OpenAI-compatible <c>/v1/embeddings</c> endpoint
/// (OpenAI, Ollama, LiteLLM, ...). Stateless: the target is passed per call so
/// configuration changes apply immediately.
/// </summary>
public class EmbeddingsClient
{
    private static readonly TimeSpan UnreachableBreakerDuration = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan StickyUrlDuration = TimeSpan.FromMinutes(10);
    private static string? _stickyUrl;
    private static DateTime _stickyUrlExpiresUtc = DateTime.MinValue;
    private static DateTime _circuitOpenUntilUtc = DateTime.MinValue;
    private static int _consecutiveUnreachable;

    /// <summary>Resets static circuit-breaker and sticky URL state (for tests).</summary>
    public static void ResetCircuitBreaker()
    {
        _stickyUrl = null;
        _stickyUrlExpiresUtc = DateTime.MinValue;
        _circuitOpenUntilUtc = DateTime.MinValue;
        _consecutiveUnreachable = 0;
    }

    /// <summary>Returns true when the embeddings endpoint circuit breaker is currently open.</summary>
    public static bool IsCircuitOpen => DateTime.UtcNow < _circuitOpenUntilUtc;

    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>Initializes a new instance of the <see cref="EmbeddingsClient"/> class.</summary>
    /// <param name="httpClientFactory">Factory for outbound HTTP clients.</param>
    public EmbeddingsClient(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>
    /// Embeds a batch of strings, preserving input order. Vectors are returned
    /// raw (not normalized), callers normalize once, where it matters.
    /// </summary>
    /// <param name="target">Endpoint, key and model to use.</param>
    /// <param name="inputs">The texts to embed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One vector per input, in input order.</returns>
    /// <exception cref="EmbeddingsException">When the endpoint errors or returns an unexpected shape.</exception>
    public async Task<List<float[]>> EmbedAsync(EmbeddingsTarget target, IReadOnlyList<string> inputs, CancellationToken cancellationToken)
    {
        if (inputs.Count == 0)
        {
            return new List<float[]>();
        }

        if (IsCircuitOpen)
        {
            throw new EmbeddingsException("Embeddings endpoint unreachable (circuit breaker open).", new HttpRequestException("Embeddings circuit breaker open"));
        }

        using var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(target.TimeoutSeconds, 5, 120));
        if (!string.IsNullOrEmpty(target.ApiKey))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", target.ApiKey);
        }

        if (target.BaseUrl.Contains("20128", StringComparison.OrdinalIgnoreCase)
            || target.BaseUrl.Contains("omniroute", StringComparison.OrdinalIgnoreCase))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Session-Source", "jellyfin-ai-search");
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Cache-Strategy", "aggressive");
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Failover-Zero-Delay", "true");
        }

        var candidateUrls = new List<string>();
        if (_stickyUrl is not null && DateTime.UtcNow < _stickyUrlExpiresUtc)
        {
            candidateUrls.Add(_stickyUrl);
        }

        if (!candidateUrls.Contains(target.BaseUrl, StringComparer.OrdinalIgnoreCase))
        {
            candidateUrls.Add(target.BaseUrl);
        }

        if (target.BaseUrl.Contains("omniroute", StringComparison.OrdinalIgnoreCase))
        {
            var alt = target.BaseUrl.Replace("omniroute", "127.0.0.1", StringComparison.OrdinalIgnoreCase);
            if (!candidateUrls.Contains(alt, StringComparer.OrdinalIgnoreCase))
            {
                candidateUrls.Add(alt);
            }
        }

        HttpResponseMessage? response = null;
        string? body = null;
        Exception? lastEx = null;
        var isSuccess = false;
        var statusCode = (int)System.Net.HttpStatusCode.BadGateway;

        try
        {
            foreach (var url in candidateUrls)
            {
                try
                {
                    response?.Dispose();
                    response = null;
                    response = await client
                        .PostAsJsonAsync(url, new { model = target.Model, input = inputs }, cancellationToken)
                        .ConfigureAwait(false);
                    body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    isSuccess = response.IsSuccessStatusCode;
                    statusCode = (int)response.StatusCode;
                    if (isSuccess)
                    {
                        _stickyUrl = url;
                        _stickyUrlExpiresUtc = DateTime.UtcNow.Add(StickyUrlDuration);
                        _consecutiveUnreachable = 0;
                        _circuitOpenUntilUtc = DateTime.MinValue;
                        lastEx = null;
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    lastEx = ex;
                }
            }
        }
        finally
        {
            response?.Dispose();
        }

        if (!isSuccess)
        {
            if (lastEx != null)
            {
                if (Interlocked.Increment(ref _consecutiveUnreachable) >= 3)
                {
                    _circuitOpenUntilUtc = DateTime.UtcNow.Add(UnreachableBreakerDuration);
                }

                throw new EmbeddingsException($"Embeddings request failed: {lastEx.Message}", lastEx);
            }

            throw new EmbeddingsException($"Embeddings request failed ({statusCode}): {Truncate(body ?? string.Empty, 300)}");
        }

        return Parse(body!, inputs.Count);
    }

    private static List<float[]> Parse(string body, int expected)
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new EmbeddingsException("Embeddings response has no data array.");
        }

        // Order by the returned index when present; otherwise keep response order.
        var rows = new List<(int Index, float[] Vector)>(expected);
        var position = 0;
        foreach (var row in data.EnumerateArray())
        {
            if (!row.TryGetProperty("embedding", out var embedding) || embedding.ValueKind != JsonValueKind.Array)
            {
                throw new EmbeddingsException("Embeddings response row has no embedding.");
            }

            var vector = new float[embedding.GetArrayLength()];
            var i = 0;
            foreach (var value in embedding.EnumerateArray())
            {
                // Servers write NaN as null. That happens when the model is not
                // an embedding model (a reranker, or llama.cpp's --pooling rank)
                // or when a GPU backend produces garbage for one input.
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out var number) || float.IsNaN(number))
                {
                    throw new EmbeddingsException(
                        "The embeddings endpoint returned empty (null or NaN) values instead of numbers. Make sure the model is an "
                        + "embedding model, not a reranker, and that the server pools embeddings (llama.cpp: --embedding with "
                        + "--pooling mean or cls, not rank).");
                }

                vector[i++] = number;
            }

            if (vector.Length == 0)
            {
                throw new EmbeddingsException("The embeddings endpoint returned an empty vector. Make sure the model is an embedding model.");
            }

            var index = row.TryGetProperty("index", out var indexElement) && indexElement.ValueKind == JsonValueKind.Number
                ? indexElement.GetInt32()
                : position;
            rows.Add((index, vector));
            position++;
        }

        if (rows.Count != expected)
        {
            throw new EmbeddingsException($"Embeddings count mismatch: got {rows.Count}, expected {expected}.");
        }

        rows.Sort((a, b) => a.Index.CompareTo(b.Index));
        return rows.ConvertAll(row => row.Vector);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>Raised when the embeddings endpoint fails or misbehaves.</summary>
public class EmbeddingsException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="EmbeddingsException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public EmbeddingsException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="EmbeddingsException"/> class with inner exception.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The inner exception.</param>
    public EmbeddingsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
