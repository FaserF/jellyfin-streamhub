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

public partial class StreamRequestService
{
    /// <summary>
    /// Gets all recorded user requests sorted newest-first.
    /// </summary>
    public IReadOnlyList<StreamRequestRecord> GetRequests() =>
        _requests.Values.OrderByDescending(r => r.CreatedUtc).ToList();

    /// <summary>
    /// Submits and auto-fulfills a media request via enabled StreamHub providers.
    /// </summary>
    public Task<StreamRequestRecord> SubmitRequestAsync(
        string title,
        string? slug,
        int? tmdbId,
        string requestedBy,
        CancellationToken cancellationToken = default) =>
        SubmitRequestAsync(title, slug, tmdbId, requestedBy, null, null, cancellationToken);

    /// <summary>
    /// Submits and auto-fulfills a media request across Fan-Edits, Consumet, Mediathek, or Movies &amp; TV.
    /// </summary>
    public async Task<StreamRequestRecord> SubmitRequestAsync(
        string title,
        string? slug,
        int? tmdbId,
        string requestedBy,
        string? preferredProvider,
        string? mediaType,
        CancellationToken cancellationToken = default)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var effectiveSlug = string.IsNullOrWhiteSpace(slug) ? SeerrBridgeService.ToSlug(title) : slug.Trim();
        var reqId = Guid.NewGuid().ToString("N")[..12];
        var user = string.IsNullOrWhiteSpace(requestedBy) ? "Jellyfin User" : requestedBy;

        var excludedTokens = Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);
        if (Providers.Consumet.ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, title, effectiveSlug))
        {
            var rejected = new StreamRequestRecord(
                reqId,
                title,
                effectiveSlug,
                user,
                "Rejected",
                $"Rejected '{title}': matched ConsumetExcludedShows blocklist.",
                DateTime.UtcNow,
                0);
            _requests[reqId] = rejected;
            _logger.LogInformation("Rejected stream request {Id} ({Title}, slug={Slug}) for {User}: matched ConsumetExcludedShows.", reqId, title, effectiveSlug, user);
            return rejected;
        }

        var resolvedSlugs = new List<string> { effectiveSlug };

        var matchedProvider = await ResolveAndSubscribeProviderAsync(title, preferredProvider, tmdbId, mediaType, config, resolvedSlugs, cancellationToken).ConfigureAwait(false);
        effectiveSlug = resolvedSlugs[0];

        var initialRecord = new StreamRequestRecord(
            reqId,
            title,
            effectiveSlug,
            user,
            "Syncing",
            $"Queued {effectiveSlug} on {matchedProvider}; syncing in background.",
            DateTime.UtcNow,
            0);
        _requests[reqId] = initialRecord;
        _logger.LogInformation("Stream request {Id} ({Title}) queued on {Provider} for {User}", LogSanitizer.Sanitize(reqId), LogSanitizer.Sanitize(title), LogSanitizer.Sanitize(matchedProvider), LogSanitizer.Sanitize(user));

        _ = Task.Run(async () =>
        {
            var prevSlug = Providers.Consumet.ConsumetStreamProvider.RequestedSlugContext.Value;
            try
            {
                if (string.Equals(matchedProvider, "consumet", StringComparison.OrdinalIgnoreCase))
                {
                    Providers.Consumet.ConsumetStreamProvider.RequestedSlugContext.Value = string.Join(",", resolvedSlugs);
                }

                int totalEpisodes;
                bool syncSuccess;
                string syncMsg;
                if (string.Equals(matchedProvider, "direct-anime", StringComparison.OrdinalIgnoreCase)
                    && _aniListCatalog != null && _sourceRegistry != null
                    && int.TryParse(resolvedSlugs.FirstOrDefault(), out var directAniListId) && directAniListId > 0)
                {
                    var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? config.DedicatedStoragePath : "/data/animekai";
                    var tmdbStr = tmdbId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var (epsTotal, seasonsSynced) = await DirectArrHelper.FulfillDirectAnimeFranchiseAsync(
                        directAniListId, title, storageRoot, _aniListCatalog, _sourceRegistry, config, _logger, CancellationToken.None, tmdbStr, mediaType).ConfigureAwait(false);
                    totalEpisodes = epsTotal;
                    syncSuccess = epsTotal > 0;
                    syncMsg = epsTotal > 0
                        ? $"Native DirectStream fulfillment completed across {seasonsSynced} season(s)."
                        : "No native DirectStream episodes found.";
                }
                else if (string.Equals(matchedProvider, "dexter", StringComparison.OrdinalIgnoreCase) && _dexterSyncService is not null)
                {
                    _ = await _dexterSyncService.SyncAsync(CancellationToken.None).ConfigureAwait(false);
                    var dexterCount = DexterLibraryService.CountProvisionedStrmOnDisk(config.Streaming, tmdbId, mediaType);
                    totalEpisodes = dexterCount;
                    syncSuccess = dexterCount > 0;
                    syncMsg = dexterCount > 0
                        ? "Dexter stream file verified on disk."
                        : $"Requested TMDB {tmdbId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"} not yet provisioned by Dexter.";
                }
                else
                {
                    var syncResult = await _syncService.SyncAllAsync(matchedProvider, CancellationToken.None).ConfigureAwait(false);
                    totalEpisodes = syncResult.TotalEpisodesSynced;
                    syncSuccess = syncResult.Success;
                    syncMsg = syncResult.Message;
                }

                var status = syncSuccess && totalEpisodes > 0 ? "Available" : "PendingRelease";
                var unitLabel = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie entries" : "episodes";
                var msg = totalEpisodes > 0
                    ? $"Synced {totalEpisodes} {unitLabel} across {resolvedSlugs.Count} entries via {matchedProvider}."
                    : $"Remembered {string.Join(", ", resolvedSlugs)} for upcoming release on {matchedProvider} ({syncMsg}).";

                if (status == "Available")
                {
                    if (string.Equals(user, "Seerr-Rescue", StringComparison.OrdinalIgnoreCase))
                    {
                        await _seerrBridge.TriggerSeerrAvailabilityScanAsync(config, CancellationToken.None, force: false).ConfigureAwait(false);
                    }
                    else
                    {
                        await _seerrBridge.NotifyFulfilledAsync(title, tmdbId, user, config, CancellationToken.None).ConfigureAwait(false);
                    }
                }

                _requests[reqId] = initialRecord with { Status = status, Message = msg, EpisodesSynced = totalEpisodes };
                if (status == "Available")
                {
                    ResolveMatchingPendingRequests(reqId, title, tmdbId, matchedProvider, totalEpisodes);
                }

                PersistPendingRequests();
                _logger.LogInformation("Stream request {Id} ({Title}) -> {Status}: {Msg}", LogSanitizer.Sanitize(reqId), LogSanitizer.Sanitize(title), LogSanitizer.Sanitize(status), LogSanitizer.Sanitize(msg));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background fulfillment failed for stream request {Id} ({Title})", LogSanitizer.Sanitize(reqId), LogSanitizer.Sanitize(title));
                _requests[reqId] = initialRecord with { Status = "Pending", Message = $"Sync error on {matchedProvider}: {ex.Message}" };
            }
            finally
            {
                Providers.Consumet.ConsumetStreamProvider.RequestedSlugContext.Value = prevSlug;
            }
        });

        await Task.CompletedTask.ConfigureAwait(false);
        return initialRecord;
    }

    private async Task<string> ResolveAndSubscribeProviderAsync(
        string title,
        string? preferredProvider,
        int? tmdbId,
        string? mediaType,
        PluginConfiguration config,
        List<string> resolvedSlugs,
        CancellationToken cancellationToken)
    {
        if (string.Equals(preferredProvider, "mediathek", StringComparison.OrdinalIgnoreCase))
        {
            await SubscribeMediathekAsync(title, config, cancellationToken).ConfigureAwait(false);
            return "mediathek";
        }

        if (string.Equals(preferredProvider, "dexter", StringComparison.OrdinalIgnoreCase))
        {
            await SubscribeDexterAsync(title, tmdbId, mediaType, config, cancellationToken).ConfigureAwait(false);
            return "dexter";
        }

        if (string.Equals(preferredProvider, "moviestv", StringComparison.OrdinalIgnoreCase))
        {
            return "moviestv";
        }

        if (string.Equals(preferredProvider, "direct-anime", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(resolvedSlugs.FirstOrDefault(), out var existingAniListId) && existingAniListId > 0) return "direct-anime";
            var hitId = (_aniListCatalog != null && config.Streaming.EnableStreamingChannels && SourceRegistry.AnyEnabled)
                ? await TryResolveDirectAnimeIdAsync(title, cancellationToken).ConfigureAwait(false)
                : null;
            if (hitId is not null) { resolvedSlugs.Clear(); resolvedSlugs.Add(hitId); return "direct-anime"; }
        }

        if (string.Equals(preferredProvider, "consumet", StringComparison.OrdinalIgnoreCase))
        {
            var forcedSlugs = await ResolveConsumetFranchiseSlugsAsync(title, config, cancellationToken).ConfigureAwait(false);
            if (forcedSlugs.Count > 0) { resolvedSlugs.Clear(); resolvedSlugs.AddRange(forcedSlugs); }
            await ConfigGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { MergeConsumetSlugs(config, resolvedSlugs); Plugin.Instance?.SaveConfiguration(); return "consumet"; }
            finally { ConfigGate.Release(); }
        }

        var isBuiltIn = title.Contains("One Piece", StringComparison.OrdinalIgnoreCase)
            || title.Contains("One Pace", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Naruto", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Bleach", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Perfect Run", StringComparison.OrdinalIgnoreCase);

        if (!isBuiltIn)
        {
            if (config.PreferNativeDirectOverConsumet
                && config.Streaming.EnableStreamingChannels
                && SourceRegistry.AnyEnabled
                && _aniListCatalog != null
                && !string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
            {
                var hitId = await TryResolveDirectAnimeIdAsync(title, cancellationToken).ConfigureAwait(false);
                if (hitId is not null)
                {
                    resolvedSlugs.Clear();
                    resolvedSlugs.Add(hitId);
                    return "direct-anime";
                }
            }

            var franchiseSlugs = await ResolveConsumetFranchiseSlugsAsync(title, config, cancellationToken).ConfigureAwait(false);
            if (franchiseSlugs.Count > 0)
            {
                resolvedSlugs.Clear();
                resolvedSlugs.AddRange(franchiseSlugs);
            }
            else if (config.Mediathek.EnableMediathek && await HasMediathekMatchAsync(title, cancellationToken).ConfigureAwait(false))
            {
                await SubscribeMediathekAsync(title, config, cancellationToken).ConfigureAwait(false);
                return "mediathek";
            }
            else if (config.Streaming.EnableDexter && config.Streaming.EnableDexterLibrarySync && tmdbId.HasValue)
            {
                await SubscribeDexterAsync(title, tmdbId, mediaType, config, cancellationToken).ConfigureAwait(false);
                return "dexter";
            }
            else if ((config.EnableMoviesProvider || config.EnableTvProvider) && _movieTvClient != null)
            {
                var mt = await _movieTvClient.SearchAsync(config, title, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (mt.Count > 0)
                {
                    return "moviestv";
                }
            }
        }

        await ConfigGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string matchedProvider;
            if (title.Contains("One Piece", StringComparison.OrdinalIgnoreCase) || title.Contains("One Pace", StringComparison.OrdinalIgnoreCase))
            {
                matchedProvider = "onepace";
                config.EnableOnePace = true;
            }
            else if (title.Contains("Naruto", StringComparison.OrdinalIgnoreCase))
            {
                matchedProvider = "narutokai";
                config.EnableNarutoKai = true;
            }
            else if (title.Contains("Bleach", StringComparison.OrdinalIgnoreCase))
            {
                matchedProvider = "bleachkai";
                config.EnableBleachKai = true;
            }
            else if (title.Contains("Perfect Run", StringComparison.OrdinalIgnoreCase))
            {
                matchedProvider = "rezero";
                config.EnableRezero = true;
            }
            else
            {
                matchedProvider = "consumet";
                MergeConsumetSlugs(config, resolvedSlugs);
            }

            Plugin.Instance?.SaveConfiguration();
            return matchedProvider;
        }
        finally
        {
            ConfigGate.Release();
        }
    }

    private async Task<bool> HasMediathekMatchAsync(string title, CancellationToken cancellationToken)
    {
        if (_mediathekClient == null)
        {
            return false;
        }

        try
        {
            var medQuery = new ApiQueryDto
            {
                Queries = new System.Collections.ObjectModel.Collection<QueryFieldsDto>
                {
                    new() { Fields = new System.Collections.ObjectModel.Collection<QueryFieldType> { QueryFieldType.Topic, QueryFieldType.Title }, Query = title }
                },
                Size = 3
            };
            var res = await _mediathekClient.SearchAsync(medQuery, cancellationToken).ConfigureAwait(false);
            return res?.Results?.Count > 0;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Mediathek lookup failed for request '{Title}'", LogSanitizer.Sanitize(title));
            return false;
        }
    }

    private async Task SubscribeDexterAsync(string title, int? tmdbId, string? mediaType, PluginConfiguration config, CancellationToken cancellationToken)
    {
        await ConfigGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            config.Streaming.EnableDexter = true;
            config.Streaming.EnableDexterLibrarySync = true;
            var token = tmdbId.HasValue
                ? $"{(string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv")}:{tmdbId.Value}"
                : title.Trim();
            var existing = (config.Streaming.DexterSubscribedItems ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!existing.Contains(token, StringComparer.OrdinalIgnoreCase))
            {
                existing.Add(token);
                config.Streaming.DexterSubscribedItems = string.Join(",", existing);
            }

            Plugin.Instance?.SaveConfiguration();
        }
        finally
        {
            ConfigGate.Release();
        }
    }

    private async Task SubscribeMediathekAsync(string title, PluginConfiguration config, CancellationToken cancellationToken)
    {
        await ConfigGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            config.Mediathek.EnableMediathek = true;
            if (!config.Mediathek.Subscriptions.Any(s => string.Equals(s.Name, title, StringComparison.OrdinalIgnoreCase)))
            {
                var useStrm = string.Equals(config.Mediathek.MediathekSyncMode, "Stream", StringComparison.OrdinalIgnoreCase)
                    || config.Mediathek.SubscriptionDefaults.DownloadSettings.UseStreamingUrlFiles;
                config.Mediathek.Subscriptions.Add(new Subscription
                {
                    Name = title,
                    IsEnabled = true,
                    Search = new SearchSettings
                    {
                        Criteria = new System.Collections.ObjectModel.Collection<QueryFieldsDto>
                        {
                            new() { Query = title, Fields = new System.Collections.ObjectModel.Collection<QueryFieldType> { QueryFieldType.Topic } }
                        }
                    },
                    Download = new DownloadSettings { UseStreamingUrlFiles = useStrm }
                });
            }

            Plugin.Instance?.SaveConfiguration();
        }
        finally
        {
            ConfigGate.Release();
        }
    }

    private async Task<List<string>> ResolveConsumetFranchiseSlugsAsync(
        string title,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var slugs = new List<string>();
        if (_httpClientFactory == null || string.IsNullOrWhiteSpace(config.ConsumetApiUrl) ||
            config.ConsumetApiUrl.Contains("api.consumet.org", StringComparison.OrdinalIgnoreCase))
        {
            return slugs;
        }

        var colonIdx = title.IndexOf(':');
        var baseQuery = (colonIdx > 2 ? title[..colonIdx] : title).Trim();
        baseQuery = Regex.Replace(baseQuery, @"\s+(?:Season\s+\d+|\d+(?:nd|rd|th)\s+Season|Part\s+\d+)\s*$", string.Empty, RegexOptions.IgnoreCase).Trim();
        var normBase = Regex.Replace(baseQuery.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
        if (normBase.Length < 3)
        {
            return slugs;
        }

        try
        {
            var baseUrl = config.ConsumetApiUrl.TrimEnd('/') + "/";
            var provider = string.IsNullOrWhiteSpace(config.ConsumetProvider) ? "hianime" : config.ConsumetProvider.ToLowerInvariant();
            var url = $"{baseUrl}anime/{Uri.EscapeDataString(provider)}/search/{Uri.EscapeDataString(baseQuery)}";
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            using var resp = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return slugs;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return slugs;
            }

            var excludedTokens = Providers.Consumet.ConsumetLibraryHygieneHelper.ParseExcludedTokens(config.ConsumetExcludedShows);

            foreach (var item in results.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var resTitle = item.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(resTitle))
                {
                    continue;
                }

                if (Regex.IsMatch(id, @"-(?=[0-9a-f]*\d)[0-9a-f]{5}(?:-\d+)?$", RegexOptions.IgnoreCase) ||
                    Providers.Consumet.ConsumetLibraryHygieneHelper.IsExcludedMatch(excludedTokens, id, resTitle))
                {
                    continue;
                }

                var decodedTitle = System.Net.WebUtility.HtmlDecode(resTitle);
                var normRes = Regex.Replace(decodedTitle.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
                if (!Regex.IsMatch(normRes, $@"(?:^|\s){Regex.Escape(normBase)}(?:\s|$)") ||
                    normRes.Contains("official pv", StringComparison.Ordinal) ||
                    normRes.Contains("recap", StringComparison.Ordinal) ||
                    normRes.Contains("digest", StringComparison.Ordinal) ||
                    Regex.IsMatch(id, @"-\d+-\d+$"))
                {
                    continue;
                }

                if (!slugs.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    slugs.Add(id);
                }
            }

            _logger.LogInformation("Resolved {Count} Consumet franchise slugs for '{Title}': {Slugs}", slugs.Count, LogSanitizer.Sanitize(title), LogSanitizer.Sanitize(string.Join(", ", slugs)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Consumet franchise slug resolution failed for {Title}", LogSanitizer.Sanitize(title));
        }

        return slugs;
    }
}
