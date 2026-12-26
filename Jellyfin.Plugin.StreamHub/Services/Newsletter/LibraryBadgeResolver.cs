using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

/// <summary>
/// Single-source-of-truth C# port of <c>repo-template/contracts/jellyfin-library-badge-mapping.v1.json</c>.
/// Maps matching Jellyfin library names to custom display labels while keeping unmatched libraries exact.
/// </summary>
public static class LibraryBadgeResolver
{
    public const string DefaultMappingSpec = "Serien=Jellyfin\nFilme=Jellyfin";

    public readonly record struct LibraryBadgeRule(string LibraryName, string BadgeLabel);

    public static IReadOnlyList<LibraryBadgeRule> ParseRules(string? raw)
    {
        var text = raw ?? DefaultMappingSpec;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<LibraryBadgeRule>();
        }

        var rules = new List<LibraryBadgeRule>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var segments = text.Split(new[] { '\n', '\r', ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawSegment in segments)
        {
            var trimmed = rawSegment.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var sepIdx = trimmed.IndexOf("->", StringComparison.Ordinal);
            var sepLen = 2;
            if (sepIdx < 0)
            {
                sepIdx = trimmed.IndexOf('=');
                sepLen = 1;
            }

            if (sepIdx <= 0)
            {
                continue;
            }

            var lib = trimmed.Substring(0, sepIdx).Trim();
            var badge = trimmed.Substring(sepIdx + sepLen).Trim();
            if (lib.Length == 0 || badge.Length == 0)
            {
                continue;
            }

            if (seen.Add(lib))
            {
                rules.Add(new LibraryBadgeRule(lib, badge));
            }
        }

        return rules;
    }

    public static string ResolveBadge(
        string? libraryName,
        string? rawSpec = null,
        string fallbackWhenUnknown = "Jellyfin")
    {
        var lib = libraryName?.Trim() ?? string.Empty;
        if (lib.Length == 0)
        {
            return fallbackWhenUnknown;
        }

        var rules = ParseRules(rawSpec ?? DefaultMappingSpec);
        var match = rules.FirstOrDefault(r => string.Equals(r.LibraryName, lib, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(match.BadgeLabel) ? lib : match.BadgeLabel;
    }
}
