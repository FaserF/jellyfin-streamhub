using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Jellyfin.Plugin.StreamHub.Services.Dexter;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.StreamHub.Providers.Movies;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;
using PluginConfiguration = Jellyfin.Plugin.StreamHub.Configuration.PluginConfiguration;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Status of a user-submitted StreamHub media request across any supported provider.
/// </summary>
public sealed record StreamRequestRecord(
    string RequestId,
    string Title,
    string Slug,
    string RequestedBy,
    string Status,
    string Message,
    DateTime CreatedUtc,
    int EpisodesSynced);

/// <summary>
/// Unified request handler across all StreamHub providers (Fan-Edits, Consumet Anime, Mediathek, Movies &amp; TV):
/// subscribes &amp; syncs .strm/.nfo entries and notifies Seerr on fulfillment.
/// </summary>
public partial class StreamRequestService
{
    private static readonly SemaphoreSlim ConfigGate = new(1, 1);
    private readonly IAnimeSyncService _syncService;
    private readonly SeerrBridgeService _seerrBridge;
    private readonly ILogger<StreamRequestService> _logger;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly IMediathekViewApiClient? _mediathekClient;
    private readonly MovieTvConsumetClient? _movieTvClient;
    private readonly DexterSyncService? _dexterSyncService;
    private readonly AniListCatalog? _aniListCatalog;
    private readonly SourceRegistry? _sourceRegistry;
    private readonly SeerrDirectScanService? _seerrDirectScan;
    private readonly ConcurrentDictionary<string, StreamRequestRecord> _requests = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamRequestService"/> class.
    /// </summary>
    public StreamRequestService(
        IAnimeSyncService syncService,
        SeerrBridgeService seerrBridge,
        ILogger<StreamRequestService> logger,
        IHttpClientFactory? httpClientFactory = null,
        IMediathekViewApiClient? mediathekClient = null,
        MovieTvConsumetClient? movieTvClient = null,
        DexterSyncService? dexterSyncService = null,
        AniListCatalog? aniListCatalog = null,
        SourceRegistry? sourceRegistry = null,
        SeerrDirectScanService? seerrDirectScan = null)
    {
        _syncService = syncService;
        _seerrBridge = seerrBridge;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _mediathekClient = mediathekClient;
        _movieTvClient = movieTvClient;
        _dexterSyncService = dexterSyncService;
        _aniListCatalog = aniListCatalog;
        _sourceRegistry = sourceRegistry;
        _seerrDirectScan = seerrDirectScan;
        LoadPersistedPendingRequests();
    }

    private string PendingStorePath
    {
        get
        {
            var dir = Plugin.Instance?.DataFolderPath;
            return string.IsNullOrWhiteSpace(dir)
                ? string.Empty
                : System.IO.Path.Combine(dir, "streamhub_pending_requests.json");
        }
    }

    private void LoadPersistedPendingRequests()
    {
        try
        {
            var path = PendingStorePath;
            if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
            {
                return;
            }

            var list = JsonSerializer.Deserialize<List<StreamRequestRecord>>(System.IO.File.ReadAllText(path));
            if (list != null)
            {
                foreach (var r in list)
                {
                    _requests[r.RequestId] = r;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load persisted pending stream requests");
        }
    }

    private readonly object _persistLock = new();

    internal int ResolveMatchingPendingRequests(string winnerRequestId, string title, int? tmdbId, string provider, int episodesSynced)
    {
        var normSlug = SeerrBridgeService.ToSlug(title);
        var tmdbMarker = tmdbId is > 0 ? $"TMDB {tmdbId.Value}" : null;
        var resolved = 0;
        foreach (var kv in _requests.ToArray())
        {
            var r = kv.Value;
            if (string.Equals(r.RequestId, winnerRequestId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(r.Status, "PendingRelease", StringComparison.OrdinalIgnoreCase) && !string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase)) continue;
            var matches = string.Equals(r.Title, title, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(normSlug) && string.Equals(r.Slug, normSlug, StringComparison.OrdinalIgnoreCase))
                || (tmdbMarker is not null && !string.IsNullOrWhiteSpace(r.Message) && r.Message.Contains(tmdbMarker, StringComparison.OrdinalIgnoreCase));
            if (!matches) continue;
            _requests[r.RequestId] = r with { Status = "Available", Message = $"Auto-resolved by fulfilled request {winnerRequestId} via {provider}.", EpisodesSynced = episodesSynced };
            resolved++;
        }

        if (resolved > 0) PersistPendingRequests();
        return resolved;
    }

    private void PersistPendingRequests()
    {
        lock (_persistLock)
        {
            try
            {
                var path = PendingStorePath;
                if (string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var pending = _requests.Values
                    .Where(r => string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(r.Status, "PendingRelease", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(r.Status, "Syncing", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var json = JsonSerializer.Serialize(pending);
                var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
                System.IO.File.WriteAllText(tmpPath, json);
                System.IO.File.Move(tmpPath, path, overwrite: true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not persist pending stream requests");
            }
        }
    }

    /// <summary>
    /// Remembers an upcoming/unreleased request so StreamHub will automatically fulfill it once episodes appear.
    /// </summary>
    public StreamRequestRecord RememberUpcomingRequest(string title, int? tmdbId, string requestedBy = "Seerr/Arr")
    {
        var slug = SeerrBridgeService.ToSlug(title);
        var existing = _requests.Values.FirstOrDefault(r =>
            (string.Equals(r.Title, title, StringComparison.OrdinalIgnoreCase) || string.Equals(r.Slug, slug, StringComparison.OrdinalIgnoreCase))
            && (string.Equals(r.Status, "PendingRelease", StringComparison.OrdinalIgnoreCase) || string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase)));
        if (existing != null)
        {
            return existing;
        }

        var reqId = Guid.NewGuid().ToString("N")[..12];
        var rec = new StreamRequestRecord(
            reqId,
            title,
            slug,
            requestedBy,
            "PendingRelease",
            $"Queued '{title}' for upcoming release; StreamHub will auto-fulfill when episodes appear.",
            DateTime.UtcNow,
            0);
        _requests[reqId] = rec;
        PersistPendingRequests();
        _logger.LogInformation("Remembered upcoming stream request {Id} ({Title}, tmdb={TmdbId})", LogSanitizer.Sanitize(reqId), LogSanitizer.Sanitize(title), tmdbId);
        return rec;
    }

    /// <summary>
    /// Polls Seerr for pending requests that can be rescued by StreamHub
    /// and retries any PendingRelease requests against Consumet.
    /// </summary>
    public async Task<int> SyncPendingRequestsAndRescueSeerrAsync(CancellationToken cancellationToken = default)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var excludedTokens = Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        var fulfilled = 0;

        var pending = _requests.Values
            .Where(r => string.Equals(r.Status, "PendingRelease", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var rec in pending)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (Providers.Consumet.ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, rec.Title, rec.Slug))
            {
                _requests[rec.RequestId] = rec with
                {
                    Status = "Rejected",
                    Message = $"Rejected '{rec.Title}': matched ConsumetExcludedShows blocklist."
                };
                _logger.LogInformation("Rejected pending stream request {Id} ({Title}, slug={Slug}): matched ConsumetExcludedShows.", rec.RequestId, rec.Title, rec.Slug);
                continue;
            }

            try
            {
                if (_seerrDirectScan is not null && config.Streaming.SeerrEnabledProviders.Length > 0 &&
                    _aniListCatalog is not null && _sourceRegistry is not null)
                {
                    var probeAnime = new Anime(0, rec.Title, [], null, string.Empty, null, null, false, []);
                    var directHit = await _seerrDirectScan.ScanAnimeAsync(probeAnime, 1, config, cancellationToken).ConfigureAwait(false);
                    if (directHit.Found)
                    {
                        var aniPage = await _aniListCatalog.BrowseAsync("search", 1, cancellationToken, rec.Title).ConfigureAwait(false);
                        var matchedAnime = aniPage.Items.FirstOrDefault(a => a.AvailableEpisodes is > 0 && DirectArrHelper.IsTitleMatch(rec.Title, a.Title));
                        if (matchedAnime is not null)
                        {
                            var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? config.DedicatedStoragePath : "/data/animekai";
                            var (_, epsWritten) = await DirectArrHelper.FulfillDirectAnimeAsync(
                                matchedAnime.Id, rec.Title, 1, null, storageRoot, _aniListCatalog, _sourceRegistry, config, _logger, cancellationToken).ConfigureAwait(false);
                            if (epsWritten > 0)
                            {
                                _requests[rec.RequestId] = rec with { Status = "Available", Message = $"Fulfilled {epsWritten} episode(s) via {directHit.ProviderName ?? "DirectStream"}.", EpisodesSynced = epsWritten };
                                fulfilled++;
                                continue;
                            }
                        }
                    }
                }


                var slugs = await ResolveConsumetFranchiseSlugsAsync(rec.Title, config, cancellationToken).ConfigureAwait(false);
                if (slugs.Count == 0)
                {
                    continue;
                }

                await ConfigGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    config.EnableConsumet = true;
                    var existing = (config.ConsumetSubscribedShows ?? string.Empty)
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();
                    foreach (var s in slugs)
                    {
                        if (!existing.Contains(s, StringComparer.OrdinalIgnoreCase))
                        {
                            existing.Add(s);
                        }
                    }

                    config.ConsumetSubscribedShows = string.Join(",", existing);
                    Plugin.Instance?.SaveConfiguration();
                }
                finally
                {
                    ConfigGate.Release();
                }

                var prevSlug = Providers.Consumet.ConsumetStreamProvider.RequestedSlugContext.Value;
                try
                {
                    Providers.Consumet.ConsumetStreamProvider.RequestedSlugContext.Value = string.Join(",", slugs);
                    var syncRes = await _syncService.SyncAllAsync("consumet", cancellationToken).ConfigureAwait(false);
                    if (syncRes.TotalEpisodesSynced > 0)
                    {
                        _requests[rec.RequestId] = rec with
                        {
                            Status = "Available",
                            Message = $"Auto-fulfilled {syncRes.TotalEpisodesSynced} episodes via consumet.",
                            EpisodesSynced = syncRes.TotalEpisodesSynced
                        };
                        fulfilled++;
                    }
                }
                finally
                {
                    Providers.Consumet.ConsumetStreamProvider.RequestedSlugContext.Value = prevSlug;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Pending request re-check failed for {Title}", rec.Title);
            }
        }

        if (fulfilled > 0 && !string.IsNullOrWhiteSpace(config.SeerrUrl) && !string.IsNullOrWhiteSpace(config.SeerrApiKey))
        {
            await _seerrBridge.TriggerSeerrAvailabilityScanAsync(config, cancellationToken, force: false).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(config.SeerrUrl) && !string.IsNullOrWhiteSpace(config.SeerrApiKey) && _httpClientFactory != null)
        {
            try
            {
                fulfilled += await RescuePendingSeerrRequestsAsync(config, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Seerr pending-request rescue check failed");
            }
        }

        PersistPendingRequests();
        return fulfilled;
    }

    internal async Task<int> RescuePendingSeerrRequestsAsync(PluginConfiguration config, CancellationToken cancellationToken)
    {
        var candidates = SeerrBridgeService.ResolveSeerrCandidateBaseUrls(config.SeerrUrl);
        if (candidates.Count == 0 || string.IsNullOrWhiteSpace(config.SeerrApiKey) || _httpClientFactory == null)
        {
            return 0;
        }

        var excludedTokens = Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        var seenTmdb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rescued = 0;
        string? workingBase = null;
        const int take = 50;

        foreach (var filter in new[] { "unavailable", "processing", "pending" })
        {
            for (var page = 0; page < 5; page++)
            {
                var skip = page * take;
                HttpResponseMessage? resp = null;
                var bases = workingBase != null ? new[] { workingBase } : candidates.ToArray();
                foreach (var candidate in bases)
                {
                    var url = $"{candidate}/api/v1/request?take={take}&skip={skip}&filter={filter}";
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.TryAddWithoutValidation("X-Api-Key", config.SeerrApiKey.Trim());
                        var attempt = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
                        if (attempt.IsSuccessStatusCode)
                        {
                            workingBase = candidate;
                            resp = attempt;
                            break;
                        }

                        _logger.LogWarning("Seerr rescue query {Url} returned HTTP {Status}", url, (int)attempt.StatusCode);
                        attempt.Dispose();
                    }
                    catch (HttpRequestException ex) when (workingBase == null && candidate != bases[^1])
                    {
                        _logger.LogDebug(ex, "Seerr rescue retrying fallback host after failure on {Url}", url);
                    }
                }

                if (resp is null)
                {
                    break;
                }

                var pageCount = 0;
                using (resp)
                {
                    var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                    {
                        break;
                    }

                    foreach (var item in results.EnumerateArray())
                    {
                        pageCount++;
                        if (!item.TryGetProperty("media", out var media)) continue;
                        if (media.TryGetProperty("status", out var statusEl) && statusEl.TryGetInt32(out var mediaStatus) && mediaStatus == 5) continue;
                        var tmdbId = media.TryGetProperty("tmdbId", out var tIdEl) && tIdEl.TryGetInt32(out var tid) ? tid : (int?)null;
                        var mediaType = media.TryGetProperty("mediaType", out var mtEl) ? mtEl.GetString() : "tv";
                        if (!tmdbId.HasValue || !seenTmdb.Add($"{mediaType}:{tmdbId.Value}")) continue;

                        var detailUrl = $"{workingBase}/api/v1/{(mediaType == "movie" ? "movie" : "tv")}/{tmdbId.Value}";
                        using var detailReq = new HttpRequestMessage(HttpMethod.Get, detailUrl);
                        detailReq.Headers.TryAddWithoutValidation("X-Api-Key", config.SeerrApiKey.Trim());
                        using var detailResp = await client.SendAsync(detailReq, cancellationToken).ConfigureAwait(false);
                        if (!detailResp.IsSuccessStatusCode)
                        {
                            _logger.LogWarning("Seerr rescue detail query {Url} returned HTTP {Status}", detailUrl, (int)detailResp.StatusCode);
                            continue;
                        }

                        var detailJson = await detailResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        using var dDoc = JsonDocument.Parse(detailJson);
                        var isAnimation = dDoc.RootElement.TryGetProperty("genres", out var genres) && genres.ValueKind == JsonValueKind.Array &&
                                          genres.EnumerateArray().Any(g => g.TryGetProperty("id", out var gid) && gid.TryGetInt32(out var idVal) && idVal == 16);
                        var title = (dDoc.RootElement.TryGetProperty("name", out var nEl) ? nEl.GetString() : null)
                                 ?? (dDoc.RootElement.TryGetProperty("title", out var tEl) ? tEl.GetString() : null);
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        if (Providers.Consumet.ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, title, SeerrBridgeService.ToSlug(title)))
                        {
                            _logger.LogInformation("Skipping excluded Seerr rescue request '{Title}' (tmdb={TmdbId}).", title, tmdbId);
                            continue;
                        }

                        var isGermanOrigin = dDoc.RootElement.TryGetProperty("originCountry", out var oc) && oc.ValueKind == JsonValueKind.Array &&
                                             oc.EnumerateArray().Any(c => string.Equals(c.GetString(), "DE", StringComparison.OrdinalIgnoreCase));
                        var hintProvider = !isAnimation && isGermanOrigin && config.Mediathek.EnableMediathek ? "mediathek"
                            : (!isAnimation && config.Streaming.EnableDexter && config.Streaming.EnableDexterLibrarySync ? "dexter"
                                : (!isAnimation && (config.EnableMoviesProvider || config.EnableTvProvider) ? "moviestv" : null));
                        if (!isAnimation && hintProvider == null) continue;

                        var activeExists = _requests.Values.Any(r =>
                            string.Equals(r.Title, title, StringComparison.OrdinalIgnoreCase) &&
                            (string.Equals(r.Status, "Available", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(r.Status, "Syncing", StringComparison.OrdinalIgnoreCase)));
                        if (!activeExists)
                        {
                            await SubmitRequestAsync(title, null, tmdbId, "Seerr-Rescue", hintProvider, mediaType, cancellationToken).ConfigureAwait(false);
                            rescued++;
                        }
                    }
                }

                if (pageCount < take)
                {
                    break;
                }
            }
        }

        return rescued;
    }

    private async Task<string?> TryResolveDirectAnimeIdAsync(string title, CancellationToken cancellationToken)
    {
        if (_aniListCatalog == null)
        {
            return null;
        }

        try
        {
            var aniPage = await _aniListCatalog.BrowseAsync("search", 1, cancellationToken, title).ConfigureAwait(false);
            var hit = aniPage.Items.FirstOrDefault(a => a.AvailableEpisodes is > 0 && DirectArrHelper.IsTitleMatch(title, a.Title));
            return hit?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Native AniList lookup failed for request '{Title}'", LogSanitizer.Sanitize(title));
            return null;
        }
    }

    private static void MergeConsumetSlugs(PluginConfiguration config, IEnumerable<string> slugs)
    {
        config.EnableConsumet = true;
        var existing = (config.ConsumetSubscribedShows ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        foreach (var s in slugs)
        {
            if (!existing.Contains(s, StringComparer.OrdinalIgnoreCase))
            {
                existing.Add(s);
            }
        }

        config.ConsumetSubscribedShows = string.Join(",", existing);
    }
}
