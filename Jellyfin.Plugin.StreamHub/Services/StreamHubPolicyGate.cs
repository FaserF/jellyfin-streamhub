using System;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Single canonical policy gate enforcing MinYear and ConsumetExcludedShows consistently
/// across Consumet sync, Newznab/Arr bridge, GapFill, DirectArr, and UnifiedAvailability.
/// </summary>
internal static class StreamHubPolicyGate
{
    internal static int ResolveEffectiveMinYear(PluginConfiguration config) =>
        config.ConsumetMinYear > 0 ? config.ConsumetMinYear : config.RecommendationMinYear;

    internal static bool IsExcluded(PluginConfiguration config, params string?[] identifiers)
    {
        var excludedTokens = ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        if (excludedTokens.Length == 0)
        {
            return false;
        }

        foreach (var raw in identifiers)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, raw))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsBelowMinYear(PluginConfiguration config, int? resolvedYear, bool isExplicitSeerrRequest)
    {
        if (isExplicitSeerrRequest)
        {
            return false;
        }

        var minYear = ResolveEffectiveMinYear(config);
        if (minYear <= 0)
        {
            return false;
        }

        return resolvedYear.HasValue && resolvedYear.Value > 0 && resolvedYear.Value < minYear;
    }

    internal static bool ShouldBlockYear(PluginConfiguration config, int? resolvedYear, bool isExplicitSeerrRequest, bool blockUnknownYear = false)
    {
        if (isExplicitSeerrRequest)
        {
            return false;
        }

        var minYear = ResolveEffectiveMinYear(config);
        if (minYear <= 0)
        {
            return false;
        }

        if (resolvedYear is null or <= 0)
        {
            return blockUnknownYear;
        }

        return resolvedYear.Value < minYear;
    }
}
