using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FaserF.Jellyfin.Common.Ai;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Models;
using Jellyfin.Plugin.StreamHub.Services;
using Jellyfin.Plugin.StreamHub.Services.Recommendations;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.ScheduledTasks;

/// <summary>
/// Scheduled task running activity-adaptive nightly recommendation refreshes and optional SuggestArr-parity auto-provisioning.
/// </summary>
public class RecommendSyncTask : IScheduledTask
{
    private readonly AiRecommendationService _recommendationService;
    private readonly UserTasteProfileService _tasteService;
    private readonly RecommendationCacheStore _cacheStore;
    private readonly RecommendationDismissalStore _dismissalStore;
    private readonly SeerrBridgeService _seerrBridge;
    private readonly ILogger<RecommendSyncTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecommendSyncTask"/> class.
    /// </summary>
    public RecommendSyncTask(
        AiRecommendationService recommendationService,
        UserTasteProfileService tasteService,
        RecommendationCacheStore cacheStore,
        RecommendationDismissalStore dismissalStore,
        SeerrBridgeService seerrBridge,
        ILogger<RecommendSyncTask> logger)
    {
        _recommendationService = recommendationService;
        _tasteService = tasteService;
        _cacheStore = cacheStore;
        _dismissalStore = dismissalStore;
        _seerrBridge = seerrBridge;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Auto-Recommend & Adaptive Cache Refresh";

    /// <inheritdoc />
    public string Key => "AnimeKaiAutoRecommendTask";

    /// <inheritdoc />
    public string Description => "Refreshes per-user recommendation caches using activity-adaptive decay tiers (Active/Moderate/Low/Dormant) and optionally provisions SuggestArr-parity recommendations.";

    /// <inheritdoc />
    public string Category => "StreamHub";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var nowUtc = DateTimeOffset.UtcNow;
        var users = _tasteService.GetUsersWithLibraries(config);

        if (users.Count > 0)
        {
            var seerrActivity = await _seerrBridge.GetSeerrUserActivityMapAsync(config, cancellationToken).ConfigureAwait(false);
            var gate = ActivityAdaptiveRefreshGate.Default;
            int refreshed = 0, skippedExcluded = 0, skippedUnused = 0, skippedDormant = 0, skippedFresh = 0;

            for (var i = 0; i < users.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var user = users[i];
                var decision = EvaluateUserDecision(gate, user, seerrActivity, config, nowUtc);
                _cacheStore.RecordDecision(
                    user.Id,
                    user.Name,
                    decision.Tier.ToString(),
                    decision.Decision.ToString(),
                    decision.Reason,
                    decision.NextEligibleUtc);

                if (decision.Decision == AdaptiveRefreshDecisionKind.Refresh)
                {
                    try
                    {
                        await _recommendationService.GenerateEveningFeedAsync(
                            new EveningFeedRequest
                            {
                                UserId = user.Id,
                                Preset = "all",
                                Count = Math.Clamp(config.RecommendationDefaultCount, 6, 12),
                                IncludeCatchUpNewEpisodes = true,
                                UseCache = false,
                                ForceRefresh = true,
                                Surface = string.Empty
                            },
                            config,
                            cancellationToken).ConfigureAwait(false);
                        refreshed++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex, "Adaptive refresh failed for user {User}", user.Name);
                    }
                }
                else
                {
                    switch (decision.Decision)
                    {
                        case AdaptiveRefreshDecisionKind.SkipExcludedAccount: skippedExcluded++; break;
                        case AdaptiveRefreshDecisionKind.SkipUnusedFeature: skippedUnused++; break;
                        case AdaptiveRefreshDecisionKind.SkipDormantPaused: skippedDormant++; break;
                        default: skippedFresh++; break;
                    }
                }

                _logger.LogInformation(
                    "RecommendSync [{User}]: tier={Tier} decision={Decision} reason=\"{Reason}\"",
                    user.Name,
                    decision.Tier,
                    decision.Decision,
                    decision.Reason);

                progress.Report((i + 1) * 80.0 / users.Count);
            }

            _logger.LogInformation(
                "Adaptive recommendation batch complete: refreshed={Refreshed}, fresh={Fresh}, unused={Unused}, dormant={Dormant}, excluded={Excluded}",
                refreshed,
                skippedFresh,
                skippedUnused,
                skippedDormant,
                skippedExcluded);
        }

        if (config.EnableAutoRecommendProvisioning)
        {
            _logger.LogInformation("Starting scheduled Auto-Recommend & Provision (DryRun={DryRun})...", config.AutoRecommendDryRun);
            var count = await _recommendationService.RunAutoProvisionAsync(config, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Auto-Recommend & Provision completed: {Count} titles provisioned.", count);
        }

        progress.Report(100);
    }

    private AdaptiveRefreshDecision EvaluateUserDecision(
        ActivityAdaptiveRefreshGate gate,
        RecommendationUserInfo user,
        IReadOnlyDictionary<string, DateTimeOffset> seerrActivity,
        PluginConfiguration config,
        DateTimeOffset nowUtc)
    {
        // Fast pre-check before heavy BuildProfile EF scan for hidden/disabled/test accounts.
        if (user.IsHidden || user.IsDisabled ||
            user.Name.Contains("test", StringComparison.OrdinalIgnoreCase) ||
            user.Name.Contains("bot", StringComparison.OrdinalIgnoreCase))
        {
            return gate.Evaluate(new AdaptiveRefreshInput
            {
                IsHidden = user.IsHidden,
                IsDisabled = user.IsDisabled,
                Username = user.Name,
                NowUtc = nowUtc
            });
        }

        var profile = _tasteService.BuildProfile(user.Id, null, config);
        var lastActivity = profile.LastPlaybackUtc;
        if (seerrActivity.TryGetValue(user.Id.ToString("N"), out var seerrById) && (!lastActivity.HasValue || seerrById > lastActivity.Value))
        {
            lastActivity = seerrById;
        }
        else if (seerrActivity.TryGetValue(user.Id.ToString("D"), out var seerrByDashId) && (!lastActivity.HasValue || seerrByDashId > lastActivity.Value))
        {
            lastActivity = seerrByDashId;
        }
        else if (seerrActivity.TryGetValue(user.Name, out var seerrByName) && (!lastActivity.HasValue || seerrByName > lastActivity.Value))
        {
            lastActivity = seerrByName;
        }

        var lastFeatureAccess = _cacheStore.GetLastAnyFeatureAccessUtc(user.Id);
        var cacheEntry = _cacheStore.GetUserEntry(user.Id);
        var dismissedCount = _dismissalStore.GetDismissed(user.Id).Count;

        var hasCache = cacheEntry?.CachedEveningFeed != null && cacheEntry.GeneratedAtUtc.HasValue;
        double? cacheAgeHours = hasCache
            ? Math.Max(0.0, (nowUtc - cacheEntry!.GeneratedAtUtc!.Value).TotalHours)
            : null;

        return gate.Evaluate(new AdaptiveRefreshInput
        {
            IsHidden = user.IsHidden,
            IsDisabled = user.IsDisabled,
            Username = user.Name,
            LastActivityDaysAgo = lastActivity.HasValue ? Math.Max(0.0, (nowUtc - lastActivity.Value).TotalDays) : null,
            LastFeatureAccessDaysAgo = lastFeatureAccess.HasValue ? Math.Max(0.0, (nowUtc - lastFeatureAccess.Value).TotalDays) : null,
            HasCache = hasCache,
            CacheAgeHours = cacheAgeHours,
            WatchedItemsDelta = cacheEntry != null ? Math.Max(0, profile.WatchedItemsCount - cacheEntry.WatchedItemsCount) : 0,
            DismissalsDelta = cacheEntry != null ? Math.Max(0, dismissedCount - cacheEntry.DismissalsCount) : 0,
            ProfileHashChanged = cacheEntry != null && !string.Equals(cacheEntry.ProfileContentHash, profile.ProfileContentHash, StringComparison.OrdinalIgnoreCase),
            NowUtc = nowUtc
        });
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        var intervalHours = Math.Clamp(Plugin.Instance?.Configuration.AutoRecommendIntervalHours ?? 24, 1, 168);
        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(intervalHours).Ticks
            }
        };
    }
}
