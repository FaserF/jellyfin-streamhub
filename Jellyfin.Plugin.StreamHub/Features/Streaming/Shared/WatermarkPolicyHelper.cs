using Jellyfin.Plugin.StreamHub.Configuration;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Evaluates whether a streaming provider ID or resolved stream host is flagged as watermarked
/// so callers can deprioritize it behind clean sources with zero video re-encoding.
/// </summary>
public static class WatermarkPolicyHelper
{
    public const string DefaultFlaggedEntries = "zoko,hianime,hianime.at,hianime.fm";

    private static string[] ParseTokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.TrimStart('.').ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsEnabled(PluginConfiguration? config) =>
        config?.DeprioritizeWatermarkedSources ?? true;

    private static string RawList(PluginConfiguration? config) =>
        config?.WatermarkedProvidersOrHosts ?? DefaultFlaggedEntries;

    public static bool IsWatermarkedProvider(string? providerId, PluginConfiguration? config)
    {
        if (!IsEnabled(config) || string.IsNullOrWhiteSpace(providerId))
        {
            return false;
        }

        var normalized = providerId.Trim().ToLowerInvariant();
        var tokens = ParseTokens(RawList(config));
        return tokens.Any(t => string.Equals(t, normalized, StringComparison.Ordinal));
    }

    public static bool IsWatermarkedHost(Uri? streamUri, PluginConfiguration? config)
    {
        if (!IsEnabled(config) || streamUri is null || string.IsNullOrWhiteSpace(streamUri.Host))
        {
            return false;
        }

        var host = streamUri.Host.Trim().TrimEnd('.').ToLowerInvariant();
        var tokens = ParseTokens(RawList(config));
        foreach (var token in tokens)
        {
            // Only treat entries containing a dot as hostnames/suffixes to avoid matching provider IDs inside arbitrary domains.
            if (!token.Contains('.', StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(host, token, StringComparison.Ordinal)
                || host.EndsWith("." + token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsWatermarkedHost(string? streamUrl, PluginConfiguration? config) =>
        Uri.TryCreate(streamUrl, UriKind.Absolute, out var uri) && IsWatermarkedHost(uri, config);

    /// <summary>
    /// Returns 0 for clean providers (preferred) and 1 for flagged watermarked providers (fallback).
    /// </summary>
    public static int WatermarkRank(string? providerId, PluginConfiguration? config) =>
        IsWatermarkedProvider(providerId, config) ? 1 : 0;

    /// <summary>
    /// Returns 0 for clean videos and 1 when either provider ID or stream host is flagged as watermarked.
    /// </summary>
    public static int WatermarkRank(string? providerId, Uri? streamUri, PluginConfiguration? config) =>
        IsWatermarkedProvider(providerId, config) || IsWatermarkedHost(streamUri, config) ? 1 : 0;
}
