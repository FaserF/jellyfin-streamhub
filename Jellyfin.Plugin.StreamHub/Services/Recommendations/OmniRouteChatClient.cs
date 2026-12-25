using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Ai;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// OpenAI-compatible chat completions client for OmniRoute delegating resilience, role cascades,
/// parameter negotiation, retries, circuit breaking, and response cleaning to <see cref="OmniRouteClient"/>
/// and <see cref="LlmJsonExtractor"/> from <c>FaserF.Jellyfin.Common</c>.
/// </summary>
public class OmniRouteChatClient
{
    private const int DefaultMaxTokens = 4096;

    private readonly HttpClient _httpClient;
    private readonly ILogger<OmniRouteChatClient> _logger;
    private readonly CoalescingAiCache<string> _responseCache = new();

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
    /// Calls the configured OmniRoute <c>/chat/completions</c> endpoint via <see cref="OmniRouteClient"/>
    /// and returns the cleaned assistant message content.
    /// </summary>
    public async Task<string> CompleteAsync(
        PluginConfiguration config,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken = default,
        string? modelOverride = null,
        int? maxTokensOverride = null,
        double? temperatureOverride = null,
        string? cacheKey = null,
        OmniRouteCascadeRole role = OmniRouteCascadeRole.Smart)
    {
        var baseUrl = NormalizeBaseUrl(config.OmniRouteBaseUrl);
        var model = !string.IsNullOrWhiteSpace(modelOverride)
            ? modelOverride.Trim()
            : (string.IsNullOrWhiteSpace(config.OmniRouteModel) ? null : config.OmniRouteModel.Trim());

        var explicitModels = BuildModelCascade(model);
        var options = new OmniRouteClientOptions
        {
            BaseUrl = baseUrl,
            ApiKey = ResolveApiKey(config),
            SessionSource = "jellyfin-streamhub",
            CacheStrategy = "auto",
            MaxRetriesPerModel = 1,
            StripThinkTags = true,
            StripMarkdownFences = true,
            ResponseCacheTtl = TimeSpan.FromHours(24)
        };

        var client = new OmniRouteClient(_httpClient, options, _responseCache);
        var maxTokens = maxTokensOverride is > 0 ? maxTokensOverride.Value : DefaultMaxTokens;
        var temperature = temperatureOverride ?? 0.6;

        try
        {
            var response = await client.ChatCompletionAsync(
                new OmniRouteChatRequest
                {
                    Role = role,
                    ExplicitModels = explicitModels,
                    Messages = new[]
                    {
                        new OmniRouteChatMessage("system", systemPrompt),
                        new OmniRouteChatMessage("user", userPrompt)
                    },
                    MaxTokens = maxTokens,
                    Temperature = temperature,
                    CacheKey = cacheKey
                },
                cancellationToken).ConfigureAwait(false);

            return response.Content;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "OmniRoute chat completion failed against {BaseUrl} (model={Model}).", baseUrl, model ?? "cascade");
            throw;
        }
    }

    /// <summary>
    /// Extracts cleaned assistant text from OpenAI-compatible chat completion JSON responses
    /// using <see cref="LlmJsonExtractor"/> (with legacy <c>choices[0].text</c> support).
    /// </summary>
    public static string ExtractAssistantContent(string responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
        {
            return string.Empty;
        }

        var cleaned = LlmJsonExtractor.CleanMessageContent(responseJson);
        if (!string.IsNullOrWhiteSpace(cleaned) && !string.Equals(cleaned, responseJson.Trim(), StringComparison.Ordinal))
        {
            return cleaned;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            if (doc.RootElement.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("text", out var legacyText)
                && legacyText.ValueKind == JsonValueKind.String)
            {
                return LlmJsonExtractor.CleanMessageContent(legacyText.GetString());
            }
        }
        catch (JsonException)
        {
            return string.Empty;
        }

        return string.Empty;
    }

    private static string NormalizeBaseUrl(string? rawBaseUrl)
    {
        var baseUrl = string.IsNullOrWhiteSpace(rawBaseUrl)
            ? "http://omniroute:20128/v1"
            : rawBaseUrl.Trim().TrimEnd('/');

        if (baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = baseUrl[..^"/chat/completions".Length].TrimEnd('/');
        }

        return baseUrl;
    }

    private static IReadOnlyList<string>? BuildModelCascade(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        var trimmed = model.Trim();
        return string.Equals(trimmed, "chat-cascade", StringComparison.OrdinalIgnoreCase)
            ? new[] { "chat-cascade", "auto/smart", "auto/fast" }
            : new[] { trimmed, "chat-cascade", "auto/smart" };
    }
}
