using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.StreamHub.Models;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

/// <summary>
/// Atomic UTF-8 JSON multi-tier cache store for personalized recommendations, weekly digests,
/// SHA-256 mood prompt results, and per-surface feature usage tracking.
/// </summary>
public sealed class RecommendationCacheStore
{
    public static readonly TimeSpan DefaultMoodCacheTtl = TimeSpan.FromHours(24);
    public static readonly TimeSpan ForceRefreshCooldown = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _filePath;
    private readonly ILogger<RecommendationCacheStore>? _logger;
    private Dictionary<string, UserRecommendationCacheEntry> _entries;

    /// <summary>
    /// Initializes a new instance using Jellyfin's plugin configuration directory.
    /// </summary>
    public RecommendationCacheStore(IApplicationPaths applicationPaths, ILogger<RecommendationCacheStore> logger)
        : this(Path.Combine(applicationPaths.PluginConfigurationsPath, "streamhub_recommendations_cache_v2.json"), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance with an explicit file path (for unit tests).
    /// </summary>
    public RecommendationCacheStore(string filePath, ILogger<RecommendationCacheStore>? logger = null)
    {
        _filePath = filePath;
        _logger = logger;
        _entries = LoadFromDisk();
    }

    /// <summary>Computes a deterministic SHA-256 hex key for a mood prompt and request scope.</summary>
    public static string ComputeMoodCacheKey(
        string? moodPrompt,
        string? mediaType,
        string? excludedGenres = null,
        string? excludedLanguages = null,
        int? minYear = null,
        int? maxYear = null,
        double? minRating = null)
    {
        var canonical = string.Join('|',
            (moodPrompt ?? string.Empty).Trim().ToLowerInvariant(),
            (mediaType ?? string.Empty).Trim().ToLowerInvariant(),
            (excludedGenres ?? string.Empty).Trim().ToLowerInvariant(),
            (excludedLanguages ?? string.Empty).Trim().ToLowerInvariant(),
            minYear?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            maxYear?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            minRating?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>Gets a cloned snapshot of a user's cache entry, or null if absent.</summary>
    public UserRecommendationCacheEntry? GetUserEntry(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        lock (_lock)
        {
            return _entries.TryGetValue(userId.ToString("N"), out var entry)
                ? Clone(entry)
                : null;
        }
    }

    /// <summary>Returns all cached entries.</summary>
    public IReadOnlyList<UserRecommendationCacheEntry> GetAllEntries()
    {
        lock (_lock)
        {
            return _entries.Values.Select(Clone).ToList();
        }
    }

    /// <summary>Returns the most recent feature-access timestamp across all consumer surfaces for a user.</summary>
    public DateTimeOffset? GetLastAnyFeatureAccessUtc(Guid userId)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(userId.ToString("N"), out var entry) || entry.LastAccessedBySurfaceUtc.Count == 0)
            {
                return null;
            }

            return entry.LastAccessedBySurfaceUtc.Values.Max();
        }
    }

    /// <summary>Records feature usage for a specific surface (e.g. launcher_home, newsletter, streamhub_ui).</summary>
    public void RecordFeatureAccess(Guid userId, string? surface, DateTimeOffset? nowUtc = null)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        var normalizedSurface = string.IsNullOrWhiteSpace(surface) ? "streamhub_ui" : surface.Trim().ToLowerInvariant();
        var stamp = nowUtc ?? DateTimeOffset.UtcNow;

        lock (_lock)
        {
            var entry = GetOrCreateLocked(userId, null);
            entry.LastAccessedBySurfaceUtc[normalizedSurface] = stamp;
            SaveToDiskLocked();
        }
    }

    /// <summary>Stores the evaluated adaptive refresh decision telemetry for a user.</summary>
    public void RecordDecision(
        Guid userId,
        string username,
        string activityTier,
        string decision,
        string reason,
        DateTimeOffset? nextEligibleRefreshUtc)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        lock (_lock)
        {
            var entry = GetOrCreateLocked(userId, username);
            entry.ActivityTier = activityTier;
            entry.LastDecision = decision;
            entry.LastDecisionReason = reason;
            entry.NextEligibleRefreshUtc = nextEligibleRefreshUtc;
            SaveToDiskLocked();
        }
    }

    /// <summary>Persists a freshly computed EveningFeed snapshot for a user.</summary>
    public void SaveEveningFeed(
        Guid userId,
        string username,
        EveningFeedResponse feed,
        string profileContentHash,
        int watchedItemsCount,
        int dismissalsCount,
        string activityTier,
        bool aiCalled,
        bool wasForced = false,
        DateTimeOffset? nowUtc = null)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        var stamp = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_lock)
        {
            var entry = GetOrCreateLocked(userId, username);
            entry.ProfileContentHash = profileContentHash;
            entry.WatchedItemsCount = watchedItemsCount;
            entry.DismissalsCount = dismissalsCount;
            entry.GeneratedAtUtc = stamp;
            entry.ActivityTier = activityTier;
            entry.CachedEveningFeed = Clone(feed);
            if (feed.WeeklyDigest != null)
            {
                entry.CachedWeeklyDigest = Clone(feed.WeeklyDigest);
            }

            if (aiCalled)
            {
                entry.LastAiCallUtc = stamp;
            }

            if (wasForced)
            {
                entry.LastForceRefreshUtc = stamp;
            }

            SaveToDiskLocked();
        }
    }

    /// <summary>Persists a freshly computed standard Generate response snapshot.</summary>
    public void SaveGenerateResponse(
        Guid userId,
        string username,
        RecommendationResponse response,
        string profileContentHash,
        int watchedItemsCount,
        int dismissalsCount,
        string activityTier,
        bool aiCalled,
        DateTimeOffset? nowUtc = null)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        var stamp = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_lock)
        {
            var entry = GetOrCreateLocked(userId, username);
            entry.ProfileContentHash = profileContentHash;
            entry.WatchedItemsCount = watchedItemsCount;
            entry.DismissalsCount = dismissalsCount;
            entry.GeneratedAtUtc = stamp;
            entry.ActivityTier = activityTier;
            entry.CachedGenerateResponse = Clone(response);
            if (aiCalled)
            {
                entry.LastAiCallUtc = stamp;
            }

            SaveToDiskLocked();
        }
    }

    /// <summary>Persists a user's weekly digest snapshot.</summary>
    public void SaveWeeklyDigest(Guid userId, string username, WeeklyDigestResponse digest)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        lock (_lock)
        {
            var entry = GetOrCreateLocked(userId, username);
            entry.CachedWeeklyDigest = Clone(digest);
            SaveToDiskLocked();
        }
    }

    /// <summary>Gets a cached mood-prompt response if still inside the TTL window.</summary>
    public RecommendationResponse? GetMoodCached(Guid userId, string moodHash, TimeSpan? ttl = null, DateTimeOffset? nowUtc = null)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(moodHash))
        {
            return null;
        }

        var maxAge = ttl ?? DefaultMoodCacheTtl;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (!_entries.TryGetValue(userId.ToString("N"), out var entry) ||
                !entry.MoodCache.TryGetValue(moodHash, out var cached))
            {
                return null;
            }

            if (now - cached.GeneratedAtUtc > maxAge)
            {
                entry.MoodCache.Remove(moodHash);
                SaveToDiskLocked();
                return null;
            }

            return Clone(cached.Response);
        }
    }

    /// <summary>Stores a mood-prompt response keyed by SHA-256 hash and prunes expired entries.</summary>
    public void SaveMoodCached(Guid userId, string username, string moodHash, RecommendationResponse response, DateTimeOffset? nowUtc = null)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(moodHash))
        {
            return;
        }

        var stamp = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_lock)
        {
            var entry = GetOrCreateLocked(userId, username);
            var expiredKeys = entry.MoodCache
                .Where(kv => stamp - kv.Value.GeneratedAtUtc > DefaultMoodCacheTtl)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in expiredKeys)
            {
                entry.MoodCache.Remove(k);
            }

            entry.MoodCache[moodHash] = new CachedMoodEntry
            {
                MoodHash = moodHash,
                GeneratedAtUtc = stamp,
                Response = Clone(response)
            };
            entry.LastAiCallUtc = stamp;
            SaveToDiskLocked();
        }
    }

    /// <summary>Checks whether a user's force-refresh cooldown has elapsed.</summary>
    public bool CanForceRefresh(Guid userId, TimeSpan? cooldown = null, DateTimeOffset? nowUtc = null)
    {
        var minCooldown = cooldown ?? ForceRefreshCooldown;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (!_entries.TryGetValue(userId.ToString("N"), out var entry) || !entry.LastForceRefreshUtc.HasValue)
            {
                return true;
            }

            return (now - entry.LastForceRefreshUtc.Value) >= minCooldown;
        }
    }

    /// <summary>Builds a diagnostic status snapshot for admin telemetry.</summary>
    public RecommendationCacheStatusResponse GetStatusSnapshot(DateTimeOffset? nowUtc = null)
    {
        lock (_lock)
        {
            var users = _entries.Values
                .OrderBy(e => e.Username, StringComparer.OrdinalIgnoreCase)
                .Select(e => new RecommendationCacheStatusEntry
                {
                    UserId = e.UserId,
                    Username = e.Username,
                    HasCache = e.CachedEveningFeed != null || e.CachedGenerateResponse != null,
                    ActivityTier = e.ActivityTier,
                    LastDecision = e.LastDecision,
                    LastDecisionReason = e.LastDecisionReason,
                    GeneratedAtUtc = e.GeneratedAtUtc,
                    NextEligibleRefreshUtc = e.NextEligibleRefreshUtc,
                    LastAnyFeatureAccessUtc = e.LastAccessedBySurfaceUtc.Count > 0 ? e.LastAccessedBySurfaceUtc.Values.Max() : null,
                    LastAccessedBySurfaceUtc = new Dictionary<string, DateTimeOffset>(e.LastAccessedBySurfaceUtc, StringComparer.OrdinalIgnoreCase),
                    WatchedItemsCount = e.WatchedItemsCount,
                    DismissalsCount = e.DismissalsCount,
                    MoodCacheEntries = e.MoodCache.Count,
                    LocalPickCount = e.CachedEveningFeed?.LocalLibraryPicks.Count ?? 0,
                    SeerrPickCount = e.CachedEveningFeed?.SeerrDiscoveryPicks.Count ?? 0,
                    CatchUpCount = e.CachedEveningFeed?.CatchUpNewEpisodes.Count ?? 0
                })
                .ToList();

            return new RecommendationCacheStatusResponse
            {
                TotalUsersCached = users.Count(u => u.HasCache),
                CheckedAtUtc = nowUtc ?? DateTimeOffset.UtcNow,
                Users = users
            };
        }
    }

    private UserRecommendationCacheEntry GetOrCreateLocked(Guid userId, string? username)
    {
        var key = userId.ToString("N");
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = new UserRecommendationCacheEntry { UserId = userId, Username = username ?? string.Empty };
            _entries[key] = entry;
        }
        else if (!string.IsNullOrWhiteSpace(username))
        {
            entry.Username = username;
        }

        return entry;
    }

    private Dictionary<string, UserRecommendationCacheEntry> LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new Dictionary<string, UserRecommendationCacheEntry>(StringComparer.OrdinalIgnoreCase);
            }

            var json = File.ReadAllText(_filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<Dictionary<string, UserRecommendationCacheEntry>>(json, JsonOptions)
                   ?? new Dictionary<string, UserRecommendationCacheEntry>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load recommendation cache from {Path}", _filePath);
            return new Dictionary<string, UserRecommendationCacheEntry>(StringComparer.OrdinalIgnoreCase);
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
            var json = JsonSerializer.Serialize(_entries, JsonOptions);
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _filePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to atomically persist recommendation cache to {Path}", _filePath);
        }
    }

    private static T Clone<T>(T value)
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!;
}
