using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Thread-safe JSON store for per-user recommendation preferences (e.g. opt-in soft boost for &gt;13 episode series).
/// </summary>
public class RecommendationPreferencesStore
{
    public const int DefaultPreferredMinEpisodes = 13;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _filePath;
    private readonly ILogger<RecommendationPreferencesStore>? _logger;
    private Dictionary<string, UserRecommendationPreferences> _data;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecommendationPreferencesStore"/> class using Jellyfin application paths.
    /// </summary>
    public RecommendationPreferencesStore(IApplicationPaths applicationPaths, ILogger<RecommendationPreferencesStore> logger)
        : this(Path.Combine(applicationPaths.PluginConfigurationsPath, "streamhub_recommendation_preferences.json"), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RecommendationPreferencesStore"/> class with an explicit file path (for tests).
    /// </summary>
    public RecommendationPreferencesStore(string filePath, ILogger<RecommendationPreferencesStore>? logger = null)
    {
        _filePath = filePath;
        _logger = logger;
        _data = LoadFromDisk();
    }

    /// <summary>
    /// Returns the stored preferences for the given user, or opt-in defaults when not yet configured.
    /// </summary>
    public UserRecommendationPreferences GetPreferences(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return CreateDefault(userId);
        }

        lock (_lock)
        {
            var key = userId.ToString("N");
            if (_data.TryGetValue(key, out var existing))
            {
                return new UserRecommendationPreferences
                {
                    UserId = existing.UserId != Guid.Empty ? existing.UserId : userId,
                    PreferLongerSeries = existing.PreferLongerSeries,
                    PreferredMinEpisodes = Math.Clamp(existing.PreferredMinEpisodes > 0 ? existing.PreferredMinEpisodes : DefaultPreferredMinEpisodes, 1, 200),
                    UpdatedAtUtc = existing.UpdatedAtUtc
                };
            }

            return CreateDefault(userId);
        }
    }

    /// <summary>
    /// Persists updated recommendation preferences for the given user.
    /// </summary>
    public UserRecommendationPreferences SetPreferences(
        Guid userId,
        bool preferLongerSeries,
        int preferredMinEpisodes = DefaultPreferredMinEpisodes)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("UserId must not be empty.", nameof(userId));
        }

        var entry = new UserRecommendationPreferences
        {
            UserId = userId,
            PreferLongerSeries = preferLongerSeries,
            PreferredMinEpisodes = Math.Clamp(preferredMinEpisodes > 0 ? preferredMinEpisodes : DefaultPreferredMinEpisodes, 1, 200),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        lock (_lock)
        {
            _data[userId.ToString("N")] = entry;
            SaveToDiskLocked();
        }

        return new UserRecommendationPreferences
        {
            UserId = entry.UserId,
            PreferLongerSeries = entry.PreferLongerSeries,
            PreferredMinEpisodes = entry.PreferredMinEpisodes,
            UpdatedAtUtc = entry.UpdatedAtUtc
        };
    }

    /// <summary>
    /// Returns a snapshot of all persisted user recommendation preferences.
    /// </summary>
    public IReadOnlyList<UserRecommendationPreferences> GetAllPreferences()
    {
        lock (_lock)
        {
            return _data.Values
                .Select(p => new UserRecommendationPreferences
                {
                    UserId = p.UserId,
                    PreferLongerSeries = p.PreferLongerSeries,
                    PreferredMinEpisodes = Math.Clamp(p.PreferredMinEpisodes > 0 ? p.PreferredMinEpisodes : DefaultPreferredMinEpisodes, 1, 200),
                    UpdatedAtUtc = p.UpdatedAtUtc
                })
                .ToList();
        }
    }

    private static UserRecommendationPreferences CreateDefault(Guid userId)
        => new()
        {
            UserId = userId,
            PreferLongerSeries = false,
            PreferredMinEpisodes = DefaultPreferredMinEpisodes,
            UpdatedAtUtc = DateTimeOffset.UnixEpoch
        };

    private Dictionary<string, UserRecommendationPreferences> LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new Dictionary<string, UserRecommendationPreferences>(StringComparer.OrdinalIgnoreCase);
            }

            var json = File.ReadAllText(_filePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, UserRecommendationPreferences>>(json, JsonOptions);
            return parsed ?? new Dictionary<string, UserRecommendationPreferences>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load recommendation preferences from {Path}", _filePath);
            return new Dictionary<string, UserRecommendationPreferences>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = _filePath + ".tmp";
            var json = JsonSerializer.Serialize(_data, JsonOptions);
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _filePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to persist recommendation preferences to {Path}", _filePath);
        }
    }
}
