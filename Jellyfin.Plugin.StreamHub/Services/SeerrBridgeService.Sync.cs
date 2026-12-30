using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public partial class SeerrBridgeService
{
    /// <summary>
    /// Triggers throttled Seerr library/availability sync jobs after StreamHub adds or prunes media.
    /// </summary>
    public async Task TriggerLibrarySyncAsync(
        PluginConfiguration config,
        bool includeFullAndAvailability,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.SeerrUrl) || string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            return;
        }

        bool runRecent;
        bool runFullAndAvailability;
        var now = DateTimeOffset.UtcNow;
        lock (AvailabilityScanLock)
        {
            runRecent = (now - _lastLibraryRecentSyncUtc) >= RecentlyAddedScanCooldown;
            runFullAndAvailability = includeFullAndAvailability && (now - _lastLibraryAvailabilitySyncUtc) >= AvailabilitySyncCooldown;
            if (runRecent) _lastLibraryRecentSyncUtc = now;
            if (runFullAndAvailability) _lastLibraryAvailabilitySyncUtc = now;
        }

        try
        {
            if (runRecent)
            {
                using var recentResp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/jellyfin-recently-added-scan/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                if (recentResp is not null)
                {
                    _logger.LogDebug("Triggered Seerr jellyfin-recently-added-scan (HTTP {Status})", (int)recentResp.StatusCode);
                }
            }

            if (runFullAndAvailability)
            {
                using var fullResp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/jellyfin-full-scan/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                using var availResp = await SendSeerrRequestAsync(
                    baseUrl => new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/settings/jobs/availability-sync/run"),
                    config,
                    cancellationToken).ConfigureAwait(false);
                _logger.LogInformation(
                    "Triggered Seerr full-scan ({FullStatus}) and availability-sync ({AvailStatus}) after StreamHub changes.",
                    fullResp is null ? 0 : (int)fullResp.StatusCode,
                    availResp is null ? 0 : (int)availResp.StatusCode);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not trigger Seerr library sync after StreamHub run");
        }
    }
}
