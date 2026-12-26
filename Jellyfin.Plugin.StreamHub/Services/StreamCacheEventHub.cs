using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>Snapshot of an active or recently completed StreamHub MKV cache entry.</summary>
public sealed record StreamCacheEntry(
    string CacheKey,
    string Provider,
    string EpisodeId,
    string Status,
    string? CachePath,
    long SizeBytes,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc);

/// <summary>Monotonically sequenced playback/cache event emitted by StreamHub.</summary>
public sealed record StreamPlaybackEvent(
    long Seq,
    string EventType,
    string CacheKey,
    string Provider,
    string EpisodeId,
    string? CachePath,
    long SizeBytes,
    DateTimeOffset TimestampUtc);

/// <summary>
/// Thread-safe event hub tracking background MKV cache progress and completion so active
/// Jellyfin sessions can auto-switch seamlessly and Launcher clients can poll typed events.
/// </summary>
public static class StreamCacheEventHub
{
    private const int MaxEvents = 128;
    private const int MaxEntries = 256;

    private static readonly object Gate = new();
    private static readonly Queue<StreamPlaybackEvent> EventRing = new();
    private static readonly ConcurrentDictionary<string, StreamCacheEntry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static long _seq;

    /// <summary>Raised synchronously on a background thread whenever a cache or prewarm event is recorded.</summary>
    public static event Action<StreamPlaybackEvent>? OnEvent;

    /// <summary>Marks a background MKV remux as started.</summary>
    public static void NotifyStarted(string cacheKey, string provider, string episodeId)
    {
        var now = DateTimeOffset.UtcNow;
        PruneIfNeeded();
        Entries[cacheKey] = new StreamCacheEntry(cacheKey, provider, episodeId, "caching", null, 0, now, null);
        Publish("cache_started", cacheKey, provider, episodeId, null, 0, now);
    }

    /// <summary>Marks a background MKV remux as complete and seekable.</summary>
    public static void NotifyReady(string cacheKey, string provider, string episodeId, string cachePath, long sizeBytes)
    {
        var now = DateTimeOffset.UtcNow;
        var started = Entries.TryGetValue(cacheKey, out var prev) ? prev.StartedUtc : now;
        PruneIfNeeded();
        Entries[cacheKey] = new StreamCacheEntry(cacheKey, provider, episodeId, "ready", cachePath, sizeBytes, started, now);
        Publish("cache_ready", cacheKey, provider, episodeId, cachePath, sizeBytes, now);
    }

    /// <summary>Marks a background MKV remux as failed.</summary>
    public static void NotifyFailed(string cacheKey, string provider, string episodeId)
    {
        var now = DateTimeOffset.UtcNow;
        var started = Entries.TryGetValue(cacheKey, out var prev) ? prev.StartedUtc : now;
        Entries[cacheKey] = new StreamCacheEntry(cacheKey, provider, episodeId, "failed", null, 0, started, now);
        Publish("cache_failed", cacheKey, provider, episodeId, null, 0, now);
    }

    /// <summary>Emits a next-episode pre-warm trigger event.</summary>
    public static void NotifyPrewarm(string cacheKey, string provider, string episodeId)
    {
        Publish("next_episode_prewarm", cacheKey, provider, episodeId, null, 0, DateTimeOffset.UtcNow);
    }

    /// <summary>Returns all events strictly newer than <paramref name="sinceSeq"/> and the latest sequence number.</summary>
    public static (long LatestSeq, IReadOnlyList<StreamPlaybackEvent> Events) GetEventsSince(long sinceSeq)
    {
        lock (Gate)
        {
            var filtered = EventRing.Where(e => e.Seq > sinceSeq).ToList();
            return (Volatile.Read(ref _seq), filtered);
        }
    }

    /// <summary>Returns a snapshot of active (caching) and ready cache entries.</summary>
    public static object GetActiveSnapshot()
    {
        var all = Entries.Values.OrderByDescending(e => e.CompletedUtc ?? e.StartedUtc).ToList();
        return new
        {
            count = all.Count,
            active = all.Where(e => e.Status == "caching").ToList(),
            ready = all.Where(e => e.Status == "ready").Take(32).ToList(),
            failed = all.Where(e => e.Status == "failed").Take(16).ToList(),
        };
    }

    /// <summary>Clears all stored state (intended for unit tests).</summary>
    internal static void ResetForTest()
    {
        lock (Gate)
        {
            EventRing.Clear();
            Entries.Clear();
            Interlocked.Exchange(ref _seq, 0);
        }
    }

    private static void Publish(
        string eventType,
        string cacheKey,
        string provider,
        string episodeId,
        string? cachePath,
        long sizeBytes,
        DateTimeOffset now)
    {
        var seq = Interlocked.Increment(ref _seq);
        var ev = new StreamPlaybackEvent(seq, eventType, cacheKey, provider, episodeId, cachePath, sizeBytes, now);
        lock (Gate)
        {
            EventRing.Enqueue(ev);
            while (EventRing.Count > MaxEvents)
            {
                EventRing.Dequeue();
            }
        }

        OnEvent?.Invoke(ev);
    }

    private static void PruneIfNeeded()
    {
        if (Entries.Count <= MaxEntries)
        {
            return;
        }

        var oldest = Entries.Values
            .OrderBy(e => e.CompletedUtc ?? e.StartedUtc)
            .Take(Entries.Count - MaxEntries / 2)
            .Select(e => e.CacheKey)
            .ToList();
        foreach (var k in oldest)
        {
            Entries.TryRemove(k, out _);
        }
    }
}
