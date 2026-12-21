using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// OpenAI-compatible chat completions client for OmniRoute (adapted from jellyfin-plugin-ai-search DirectChatClient).
/// Automatically negotiates <c>max_tokens</c> vs <c>max_completion_tokens</c> and retries transient empty responses.
/// </summary>
public class OmniRouteChatClient
{
    private const int DefaultMaxTokens = 4096;
    private static readonly ConcurrentDictionary<string, bool> UseMaxCompletionTokensCache = new(StringComparer.Ordinal);

    private readonly HttpClient _httpClient;
    private readonly ILogger<OmniRouteChatClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OmniRouteChatClient"/> class.
    /// </summary>
    public OmniRouteChatClient(HttpClient httpClient, ILogger<OmniRouteChatClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the effective OmniRoute API key from plugin config or environment variable.
    /// </summary>
    public static string? ResolveApiKey(PluginConfiguration config)
        => !string.IsNullOrWhiteSpace(config.OmniRouteApiKey)
            ? config.OmniRouteApiKey.Trim()
            : Environment.GetEnvironmentVariable("OMNIROUTE_API_KEY")?.Trim();

    /// <summary>
    /// Calls the configured OmniRoute <c>/chat/completions</c> endpoint and returns the assistant message content.
    /// </summary>
    public async Task<string> CompleteAsync(
        PluginConfiguration config,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken = default,
        string? modelOverride = null,
        int? maxTokensOverride = null,
        double? temperatureOverride = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(config.OmniRouteBaseUrl)
            ? "http://omniroute:20128/v1"
            : config.OmniRouteBaseUrl.Trim().TrimEnd('/');

        var endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/chat/completions";

        var model = !string.IsNullOrWhiteSpace(modelOverride)
            ? modelOverride.Trim()
            : (string.IsNullOrWhiteSpace(config.OmniRouteModel) ? "chat-cascade" : config.OmniRouteModel.Trim());

        var maxTokens = maxTokensOverride is > 0 ? maxTokensOverride.Value : DefaultMaxTokens;
        var temperature = temperatureOverride ?? 0.6;

        var cacheKey = $"{endpoint}|{model}";
        var useMaxCompletionTokens = UseMaxCompletionTokensCache.GetValueOrDefault(cacheKey, false);
        var apiKey = ResolveApiKey(config);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var payload = BuildPayload(model, systemPrompt, userPrompt, useMaxCompletionTokens, maxTokens, temperature);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                UseMaxCompletionTokensCache[cacheKey] = useMaxCompletionTokens;
                var content = ExtractAssistantContent(body);
                if (!string.IsNullOrWhiteSpace(content))
                {
                    return content;
                }

                if (attempt == 0)
                {
                    _logger.LogDebug("OmniRoute returned empty content on attempt 1; retrying with lower temperature.");
                    temperature = 0.3;
                    continue;
                }

                return string.Empty;
            }

            if (attempt == 0 && (int)response.StatusCode is 400 or 422 &&
                body.Contains("max_completion_tokens", StringComparison.OrdinalIgnoreCase))
            {
                useMaxCompletionTokens = true;
                continue;
            }

            if (attempt == 0 && (int)response.StatusCode == 400 &&
                !string.Equals(model, "chat-cascade", StringComparison.OrdinalIgnoreCase) &&
                body.Contains("not available", StringComparison.OrdinalIgnoreCase))
            {
                model = "chat-cascade";
                continue;
            }

            _logger.LogWarning("OmniRoute chat completion failed ({Status}): {Body}", (int)response.StatusCode, Truncate(body, 300));
            throw new InvalidOperationException($"OmniRoute returned HTTP {(int)response.StatusCode}: {Truncate(body, 200)}");
        }

        throw new InvalidOperationException("OmniRoute chat completion failed after retry.");
    }

    private static string BuildPayload(string model, string systemPrompt, string userPrompt, bool useMaxCompletionTokens, int maxTokens, double temperature)
    {
        var messages = new object[]
        {
            new { role = "system", content = systemPrompt },
            new { role = "user", content = userPrompt }
        };

        if (useMaxCompletionTokens)
        {
            return JsonSerializer.Serialize(new
            {
                model,
                messages,
                max_completion_tokens = maxTokens,
                temperature
            });
        }

        return JsonSerializer.Serialize(new
        {
            model,
            messages,
            max_tokens = maxTokens,
            temperature
        });
    }

    /// <summary>
    /// Extracts assistant text from OpenAI-compatible responses (plain string, array of text parts,
    /// or legacy <c>choices[0].text</c>), returning empty string when absent so callers can retry cleanly.
    /// </summary>
    public static string ExtractAssistantContent(string responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var first = choices[0];
            if (first.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
            {
                if (msg.TryGetProperty("content", out var content))
                {
                    if (content.ValueKind == JsonValueKind.String)
                    {
                        var str = content.GetString();
                        if (!string.IsNullOrWhiteSpace(str))
                        {
                            return str;
                        }
                    }
                    else if (content.ValueKind == JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var part in content.EnumerateArray())
                        {
                            if (part.ValueKind == JsonValueKind.String)
                            {
                                sb.Append(part.GetString());
                            }
                            else if (part.ValueKind == JsonValueKind.Object &&
                                     part.TryGetProperty("text", out var txt) &&
                                     txt.ValueKind == JsonValueKind.String)
                            {
                                sb.Append(txt.GetString());
                            }
                        }

                        var joined = sb.ToString();
                        if (!string.IsNullOrWhiteSpace(joined))
                        {
                            return joined;
                        }
                    }
                }

                if (msg.TryGetProperty("reasoning_content", out var reasoning) &&
                    reasoning.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(reasoning.GetString()))
                {
                    return reasoning.GetString()!;
                }
            }

            if (first.TryGetProperty("text", out var legacyText) && legacyText.ValueKind == JsonValueKind.String)
            {
                return legacyText.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
            return string.Empty;
        }

        return string.Empty;
    }

    private static string Truncate(string value, int maxLength)
        => string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength] + "...";
}
