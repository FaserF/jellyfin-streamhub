using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FaserF.Jellyfin.Common.Recommendations;
using Jellyfin.Plugin.StreamHub.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Normalized title keys and TMDb IDs collected from sync exclusion lists across StreamHub and sibling plugins.
/// </summary>
public sealed record SyncExclusions(HashSet<string> TitleKeys, HashSet<int> TmdbIds)
{
    public static readonly SyncExclusions Empty = new(
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<int>());

    public bool IsExcluded(string? title, int? tmdbId)
    {
        if (tmdbId.HasValue && tmdbId.Value > 0 && TmdbIds.Contains(tmdbId.Value))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            var key = RecommendationGenreHelpers.NormalizeTitleKey(TasteProfileHelpers.CleanDisplayTitle(title));
            if (key.Length > 0 && TitleKeys.Contains(key))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Reads sync exclusion lists from StreamHub (<c>ConsumetExcludedShows</c>, <c>NewsletterExcludedTitles</c>)
/// and sibling <c>Jellyfin.Plugin.Emby.xml</c> (mtime-cached).
/// </summary>
public class SyncExclusionReader
{
    private static readonly Regex ConsumetSlugHashRegex = new(
        @"-(?=[0-9a-f]*\d)[0-9a-f]{5}(?:-\d+)?$|-\d+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly object _lock = new();
    private readonly string _pluginConfigPath;
    private readonly ILogger<SyncExclusionReader>? _logger;
    private DateTime _cachedEmbyMtimeUtc = DateTime.MinValue;
    private SyncExclusions _cachedEmby = SyncExclusions.Empty;

    /// <summary>
    /// Initializes a new instance using Jellyfin's plugin configuration directory.
    /// </summary>
    public SyncExclusionReader(IApplicationPaths applicationPaths, ILogger<SyncExclusionReader> logger)
        : this(applicationPaths.PluginConfigurationsPath, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance with an explicit configuration directory path (for unit tests).
    /// </summary>
    public SyncExclusionReader(string pluginConfigurationsPath, ILogger<SyncExclusionReader>? logger = null)
    {
        _pluginConfigPath = pluginConfigurationsPath ?? string.Empty;
        _logger = logger;
    }

    /// <summary>
    /// Returns all active sync exclusions when <see cref="PluginConfiguration.RecommendationExcludeSyncExclusions"/> is true;
    /// otherwise returns <see cref="SyncExclusions.Empty"/>.
    /// </summary>
    public SyncExclusions ReadExclusions(PluginConfiguration config)
    {
        if (config == null || !config.RecommendationExcludeSyncExclusions)
        {
            return SyncExclusions.Empty;
        }

        var titleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tmdbIds = new HashSet<int>();

        // 1. StreamHub ConsumetExcludedShows
        if (!string.IsNullOrWhiteSpace(config.ConsumetExcludedShows))
        {
            foreach (var token in Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows))
            {
                AddTitleKey(titleKeys, token.Replace('-', ' ').Trim());
                var readable = ConsumetSlugHashRegex.Replace(token, string.Empty).Replace('-', ' ').Trim();
                AddTitleKey(titleKeys, readable);
            }
        }

        // 2. StreamHub NewsletterExcludedTitles
        if (!string.IsNullOrWhiteSpace(config.NewsletterExcludedTitles))
        {
            foreach (var part in config.NewsletterExcludedTitles.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddTitleKey(titleKeys, part);
            }
        }

        // 3. Sibling Jellyfin.Plugin.Emby.xml (mtime-cached)
        var emby = ReadEmbyExclusionsCached();
        titleKeys.UnionWith(emby.TitleKeys);
        tmdbIds.UnionWith(emby.TmdbIds);

        return new SyncExclusions(titleKeys, tmdbIds);
    }

    private SyncExclusions ReadEmbyExclusionsCached()
    {
        if (string.IsNullOrWhiteSpace(_pluginConfigPath))
        {
            return SyncExclusions.Empty;
        }

        var embyPath = Path.Combine(_pluginConfigPath, "Jellyfin.Plugin.Emby.xml");
        lock (_lock)
        {
            try
            {
                if (!File.Exists(embyPath))
                {
                    _cachedEmbyMtimeUtc = DateTime.MinValue;
                    _cachedEmby = SyncExclusions.Empty;
                    return _cachedEmby;
                }

                var mtime = File.GetLastWriteTimeUtc(embyPath);
                if (mtime == _cachedEmbyMtimeUtc)
                {
                    return _cachedEmby;
                }

                var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var ids = new HashSet<int>();
                var doc = XDocument.Load(embyPath);
                var root = doc.Root;
                if (root != null)
                {
                    var rawIds = root.Element("ExcludedTmdbIds")?.Value;
                    if (!string.IsNullOrWhiteSpace(rawIds))
                    {
                        foreach (var part in rawIds.Split(new[] { ',', ';', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (int.TryParse(part, out var id) && id > 0)
                            {
                                ids.Add(id);
                            }
                        }
                    }

                    foreach (var elemName in new[] { "ExcludedSeriesTitles", "ExcludedMovieTitles" })
                    {
                        var rawTitles = root.Element(elemName)?.Value;
                        if (string.IsNullOrWhiteSpace(rawTitles))
                        {
                            continue;
                        }

                        foreach (var part in rawTitles.Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            AddTitleKey(titles, part);
                        }
                    }
                }

                _cachedEmby = new SyncExclusions(titles, ids);
                _cachedEmbyMtimeUtc = mtime;
                return _cachedEmby;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to read Emby sync exclusions from {Path}", embyPath);
                return _cachedEmby;
            }
        }
    }

    private static void AddTitleKey(HashSet<string> target, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var cleaned = TasteProfileHelpers.CleanDisplayTitle(raw);
        var key = RecommendationGenreHelpers.NormalizeTitleKey(cleaned);
        if (key.Length >= 2)
        {
            target.Add(key);
        }

        var rawKey = RecommendationGenreHelpers.NormalizeTitleKey(raw);
        if (rawKey.Length >= 2)
        {
            target.Add(rawKey);
        }
    }
}
