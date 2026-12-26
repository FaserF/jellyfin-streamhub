using System.Collections.Concurrent;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Prevents live-piped or missing-runtime Consumet .strm streams from being falsely marked as
/// completely watched (Played = true) when the user backs out before finishing the episode.
/// </summary>
public sealed class ConsumetPlaybackGuardService : IHostedService
{
    private const double CompletionThresholdRatio = 0.85;
    private static readonly long MinValidRuntimeTicks = TimeSpan.FromMinutes(3).Ticks;

    private sealed class ActiveStreamSession
    {
        public string SessionId { get; init; } = string.Empty;
        public Guid UserId { get; init; }
        public Guid ItemId { get; init; }
        public string ItemName { get; init; } = string.Empty;
        public string StrmPath { get; init; } = string.Empty;
        public string MediaPath { get; init; } = string.Empty;
        public long RunTimeTicks { get; set; }
        public long PositionTicks { get; set; }
        public int SwitchedToCached;
        public int PrewarmedNext;
    }

    private readonly ISessionManager _sessionManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IUserManager _userManager;
    private readonly ILogger<ConsumetPlaybackGuardService> _logger;
    private readonly ConcurrentDictionary<(Guid UserId, Guid ItemId), bool> _playedAtStart = new();
    private readonly ConcurrentDictionary<(Guid UserId, Guid ItemId), long> _lastProgressTicks = new();
    private readonly ConcurrentDictionary<string, ActiveStreamSession> _activeSessions = new(StringComparer.OrdinalIgnoreCase);

    public ConsumetPlaybackGuardService(
        ISessionManager sessionManager,
        IUserDataManager userDataManager,
        IUserManager userManager,
        ILogger<ConsumetPlaybackGuardService> logger)
    {
        _sessionManager = sessionManager;
        _userDataManager = userDataManager;
        _userManager = userManager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart += OnPlaybackStart;
        _sessionManager.PlaybackProgress += OnPlaybackProgress;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        StreamCacheEventHub.OnEvent += OnStreamCacheEvent;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart -= OnPlaybackStart;
        _sessionManager.PlaybackProgress -= OnPlaybackProgress;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        StreamCacheEventHub.OnEvent -= OnStreamCacheEvent;
        _playedAtStart.Clear();
        _lastProgressTicks.Clear();
        _activeSessions.Clear();
        return Task.CompletedTask;
    }

    private void OnPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (e.Item == null || e.Session == null || e.Session.UserId.Equals(Guid.Empty) || (e.PlaybackPositionTicks ?? 0) <= 0)
            {
                return;
            }

            if (IsConsumetOrStrmItem(e.Item, e.MediaInfo?.Path, e.MediaSourceId))
            {
                var ticks = e.PlaybackPositionTicks!.Value;
                _lastProgressTicks[(e.Session.UserId, e.Item.Id)] = ticks;
                var session = _activeSessions.GetOrAdd(e.Session.Id, sid => new ActiveStreamSession
                {
                    SessionId = sid,
                    UserId = e.Session.UserId,
                    ItemId = e.Item.Id,
                    ItemName = e.Item.Name ?? string.Empty,
                    StrmPath = e.Item.Path ?? string.Empty,
                    MediaPath = e.MediaInfo?.Path ?? string.Empty,
                    RunTimeTicks = Math.Max(e.Item.RunTimeTicks ?? 0, e.MediaInfo?.RunTimeTicks ?? 0),
                });
                session.PositionTicks = ticks;
                var rt = Math.Max(session.RunTimeTicks, Math.Max(e.Item.RunTimeTicks ?? 0, e.MediaInfo?.RunTimeTicks ?? 0));
                if (rt > 0)
                {
                    session.RunTimeTicks = rt;
                }

                TryTriggerNextEpisodePrewarm(session, ticks, rt);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ConsumetPlaybackGuardService failed to record PlaybackProgress");
        }
    }

    private void TryTriggerNextEpisodePrewarm(ActiveStreamSession session, long positionTicks, long runtimeTicks)
    {
        if (Plugin.Instance?.Configuration?.EnableNextEpisodePrefetch == false)
        {
            return;
        }

        if (!ShouldTriggerPrewarm(runtimeTicks, positionTicks) || Interlocked.CompareExchange(ref session.PrewarmedNext, 1, 0) != 0)
        {
            return;
        }

        var (provider, episodeId) = ExtractProviderAndEpisode(session.MediaPath, session.StrmPath);
        if (!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(episodeId))
        {
            var cfg = Plugin.Instance?.Configuration;
            var consumetUrl = string.IsNullOrWhiteSpace(cfg?.ConsumetApiUrl) ? "http://consumet-proxy:3000" : cfg!.ConsumetApiUrl!;
            var cat = string.Equals(cfg?.ConsumetPreferredAudio, "sub", StringComparison.OrdinalIgnoreCase) ? "sub" : "dub";
            var ytBase = string.IsNullOrWhiteSpace(cfg?.YouTubePluginBaseUrl) ? "http://127.0.0.1:8096" : cfg!.YouTubePluginBaseUrl.Trim().TrimEnd('/');
            MkvDualAudioHelper.ScheduleNextEpisodePrefetch(consumetUrl, provider, episodeId, cat, ytBase, _logger);
            StreamCacheEventHub.NotifyPrewarm($"{provider}_{episodeId}", provider, episodeId);
            _logger.LogInformation("Triggered 75% next-episode pre-warm for '{Item}' ({Provider}/{Ep})", session.ItemName, provider, episodeId);
        }
    }

    private void OnStreamCacheEvent(StreamPlaybackEvent ev)
    {
        if (!string.Equals(ev.EventType, "cache_ready", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Plugin.Instance?.Configuration?.AutoSwitchToCachedStream == false)
        {
            return;
        }

        foreach (var session in _activeSessions.Values)
        {
            if (session.PositionTicks <= TimeSpan.FromSeconds(5).Ticks)
            {
                continue;
            }

            if (!SessionMatchesCacheEvent(session.MediaPath, session.StrmPath, ev))
            {
                continue;
            }

            if (Interlocked.CompareExchange(ref session.SwitchedToCached, 1, 0) != 0)
            {
                continue;
            }

            _ = Task.Run(() => SwitchSessionToCachedAsync(session, ev));
        }
    }

    private async Task SwitchSessionToCachedAsync(ActiveStreamSession session, StreamPlaybackEvent ev)
    {
        try
        {
            await _sessionManager.SendMessageCommand(
                null,
                session.SessionId,
                new MessageCommand
                {
                    Header = "StreamHub",
                    Text = "Full seekable stream ready — resuming seamlessly…",
                    TimeoutMs = 4000,
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not send StreamHub cache-ready message to session {Session}", session.SessionId);
        }

        try
        {
            await _sessionManager.SendPlayCommand(
                null,
                session.SessionId,
                new PlayRequest
                {
                    ItemIds = new[] { session.ItemId },
                    PlayCommand = PlayCommand.PlayNow,
                    StartPositionTicks = session.PositionTicks,
                },
                CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation(
                "Auto-switched session {Session} for '{Item}' to cached MKV {Key} at {PosSec:F0}s",
                session.SessionId,
                session.ItemName,
                ev.CacheKey,
                TimeSpan.FromTicks(session.PositionTicks).TotalSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Auto-switch to cached MKV failed for session {Session} ('{Item}')", session.SessionId, session.ItemName);
        }
    }

    internal static bool ShouldTriggerPrewarm(long runtimeTicks, long positionTicks) =>
        runtimeTicks >= MinValidRuntimeTicks && positionTicks >= (long)(runtimeTicks * 0.75);

    internal static bool SessionMatchesCacheEvent(string? mediaPath, string? strmPath, StreamPlaybackEvent ev)
    {
        var ep = ev.EpisodeId;
        var key = ev.CacheKey;
        bool ContainsToken(string? haystack, string? token) =>
            !string.IsNullOrWhiteSpace(haystack) &&
            !string.IsNullOrWhiteSpace(token) &&
            token.Length >= 3 &&
            haystack.Contains(token, StringComparison.OrdinalIgnoreCase);

        return ContainsToken(mediaPath, ep) || ContainsToken(strmPath, ep) ||
               ContainsToken(mediaPath, key) || ContainsToken(strmPath, key);
    }

    internal static (string? Provider, string? EpisodeId) ExtractProviderAndEpisode(string? mediaPath, string? strmPath)
    {
        foreach (var candidate in new[] { mediaPath, strmPath })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var idx = candidate.IndexOf("/Stream/consumet/", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                continue;
            }

            var tail = candidate[(idx + "/Stream/consumet/".Length)..].Split('?')[0];
            var parts = tail.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var ep = parts[1].EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
                return (Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(ep));
            }
        }

        return (null, null);
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (e.Item == null || e.Session == null || e.Session.UserId.Equals(Guid.Empty))
            {
                return;
            }

            if (!IsConsumetOrStrmItem(e.Item, e.MediaInfo?.Path, e.MediaSourceId))
            {
                return;
            }

            var user = _userManager.GetUserById(e.Session.UserId);
            if (user == null)
            {
                return;
            }

            _activeSessions[e.Session.Id] = new ActiveStreamSession
            {
                SessionId = e.Session.Id,
                UserId = e.Session.UserId,
                ItemId = e.Item.Id,
                ItemName = e.Item.Name ?? string.Empty,
                StrmPath = e.Item.Path ?? string.Empty,
                MediaPath = e.MediaInfo?.Path ?? string.Empty,
                RunTimeTicks = Math.Max(e.Item.RunTimeTicks ?? 0, e.MediaInfo?.RunTimeTicks ?? 0),
                PositionTicks = e.PlaybackPositionTicks ?? 0,
            };

            var data = _userDataManager.GetUserData(user, e.Item);
            _playedAtStart[(e.Session.UserId, e.Item.Id)] = data?.Played == true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ConsumetPlaybackGuardService failed to record PlaybackStart state");
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (e.Item == null || e.Session == null || e.Session.UserId.Equals(Guid.Empty))
            {
                return;
            }

            var key = (e.Session.UserId, e.Item.Id);
            var hadStart = _playedAtStart.TryRemove(key, out var wasAlreadyPlayed);
            _lastProgressTicks.TryRemove(key, out var lastProgressTicks);
            _activeSessions.TryRemove(e.Session.Id, out _);

            if (!IsConsumetOrStrmItem(e.Item, e.MediaInfo?.Path, e.MediaSourceId))
            {
                return;
            }

            var user = _userManager.GetUserById(e.Session.UserId);
            if (user == null)
            {
                return;
            }

            _activeSessions[e.Session.Id] = new ActiveStreamSession
            {
                SessionId = e.Session.Id,
                UserId = e.Session.UserId,
                ItemId = e.Item.Id,
                ItemName = e.Item.Name ?? string.Empty,
                StrmPath = e.Item.Path ?? string.Empty,
                MediaPath = e.MediaInfo?.Path ?? string.Empty,
                RunTimeTicks = Math.Max(e.Item.RunTimeTicks ?? 0, e.MediaInfo?.RunTimeTicks ?? 0),
                PositionTicks = e.PlaybackPositionTicks ?? 0,
            };

            var data = _userDataManager.GetUserData(user, e.Item);
            if (data == null)
            {
                return;
            }

            var positionTicks = Math.Max(e.PlaybackPositionTicks ?? 0, Math.Max(data.PlaybackPositionTicks, lastProgressTicks));
            var wasLive = MkvRemuxHelper.WasLiveStreamedRecently(e.MediaInfo?.Path, e.Item.Path);

            if (!ShouldRevertPlayedOnStop(
                    hadStart && wasAlreadyPlayed,
                    data.Played,
                    e.PlayedToCompletion,
                    positionTicks,
                    e.Item.RunTimeTicks,
                    e.MediaInfo?.RunTimeTicks,
                    e.Item is Movie,
                    wasLive))
            {
                if (positionTicks > 0 && data.PlaybackPositionTicks <= 0)
                {
                    data.PlaybackPositionTicks = positionTicks;
                    _userDataManager.SaveUserData(user, e.Item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
                }

                return;
            }

            data.Played = false;
            if (positionTicks > 0 && data.PlaybackPositionTicks <= 0)
            {
                data.PlaybackPositionTicks = positionTicks;
            }

            if (data.PlayCount > 0 && !(hadStart && wasAlreadyPlayed))
            {
                data.PlayCount = Math.Max(0, data.PlayCount - 1);
            }

            _userDataManager.SaveUserData(user, e.Item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
            _logger.LogInformation(
                "Reverted false Played=true on stop for '{Item}' (pos={PosSec:F0}s, live={Live})",
                e.Item.Name,
                TimeSpan.FromTicks(positionTicks).TotalSeconds,
                wasLive);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ConsumetPlaybackGuardService error handling PlaybackStopped for '{Item}'", e.Item?.Name);
        }
    }

    internal static bool IsConsumetOrStrmItem(BaseItem item, string? mediaPath, string? mediaSourceId)
    {
        if (!string.IsNullOrWhiteSpace(mediaSourceId) &&
            mediaSourceId.Contains("_consumet_", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(mediaPath) &&
            mediaPath.Contains("/AnimeKai/Stream/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(item.Path) &&
               item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldRevertPlayedOnStop(
        bool wasAlreadyPlayedAtStart,
        bool isPlayedNow,
        bool playedToCompletion,
        long positionTicks,
        long? itemRunTimeTicks,
        long? mediaSourceRunTimeTicks,
        bool isMovie,
        bool wasLiveStreamed)
    {
        if (wasAlreadyPlayedAtStart)
        {
            return false;
        }

        if (!isPlayedNow && !playedToCompletion)
        {
            return false;
        }

        if (playedToCompletion && positionTicks >= TimeSpan.FromMinutes(5).Ticks)
        {
            return false;
        }

        var candidateRuntime = Math.Max(itemRunTimeTicks ?? 0, mediaSourceRunTimeTicks ?? 0);
        var effectiveRuntimeTicks = candidateRuntime >= MinValidRuntimeTicks
            ? candidateRuntime
            : TimeSpan.FromMinutes(isMovie ? 105 : 24).Ticks;

        var thresholdTicks = (long)(effectiveRuntimeTicks * CompletionThresholdRatio);
        return positionTicks < thresholdTicks || (wasLiveStreamed && positionTicks <= 0);
    }
}
