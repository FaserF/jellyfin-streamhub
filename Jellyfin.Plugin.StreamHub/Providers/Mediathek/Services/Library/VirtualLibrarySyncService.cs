using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Configuration;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Media;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;
using static Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Library.VirtualLibraryNfoWriter;

namespace Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Library;

/// <summary>
/// Implements virtual streaming library synchronization using .strm and .nfo pointers.
/// </summary>
public partial class VirtualLibrarySyncService : IVirtualLibrarySyncService
{
    private static readonly char[] TopicSeparators = [',', ';'];
    private static readonly char[] LegacyDirtyChars = ['–', '—', '‧'];

    private readonly ILogger<VirtualLibrarySyncService> _logger;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly IMediathekViewApiClient _apiClient;
    private readonly IVideoParser _videoParser;
    private readonly ILibraryManager? _libraryManager;
    private readonly IMediathekTopicResolver? _topicResolver;

    private IReadOnlyCollection<string> _activeTopics = Array.Empty<string>();

    /// <summary>
    /// Initializes a new instance of the <see cref="VirtualLibrarySyncService"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="apiClient">The MediathekView API client.</param>
    /// <param name="videoParser">The video parser.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="topicResolver">The dynamic topic resolver (live catalogue, subscriptions, dismissals).</param>
    public VirtualLibrarySyncService(
        ILogger<VirtualLibrarySyncService> logger,
        IConfigurationProvider configurationProvider,
        IMediathekViewApiClient apiClient,
        IVideoParser videoParser,
        ILibraryManager? libraryManager = null,
        IMediathekTopicResolver? topicResolver = null)
    {
        _logger = logger;
        _configurationProvider = configurationProvider;
        _apiClient = apiClient;
        _videoParser = videoParser;
        _libraryManager = libraryManager;
        _topicResolver = topicResolver;
    }

    /// <inheritdoc />
    public async Task<int> SyncVirtualLibraryAsync(CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            _logger.LogDebug("Virtual library sync skipped: configuration unavailable.");
            return 0;
        }

        if (!config.EnableMediathek || !config.VirtualLibrary.EnableVirtualLibrary)
        {
            _logger.LogDebug("Virtual library sync is disabled in configuration; cleaning up stale virtual files.");
            VirtualLibraryCleaner.CleanupDisabledVirtualLibrary(config, _logger, cancellationToken);
            return 0;
        }

        var rootPath = config.VirtualLibrary.VirtualLibraryPath;
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            _logger.LogWarning("Virtual library path is not configured.");
            return 0;
        }

        if (!Directory.Exists(rootPath))
        {
            Directory.CreateDirectory(rootPath);
        }

        var topics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Dynamically discovered topics (live broadcaster catalogue + custom topics + subscriptions),
        //    filtered through the shared recommendation dismissal store - identical basis to the
        //    AnimeKai/Consumet sync, which also derives its candidates from live feeds instead of a static list.
        if (_topicResolver != null)
        {
            foreach (var resolvedTopic in await _topicResolver.ResolveTopicsAsync(config, cancellationToken).ConfigureAwait(false))
            {
                topics.Add(resolvedTopic);
            }
        }

        // 2. Fallback without resolver: custom topics and subscriptions only.
        if (topics.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(config.VirtualLibrary.CustomTopics))
            {
                foreach (var t in config.VirtualLibrary.CustomTopics.Split(TopicSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    topics.Add(t);
                }
            }

            if (config.VirtualLibrary.IncludeSubscriptions)
            {
                foreach (var sub in config.Subscriptions)
                {
                    if (!string.IsNullOrWhiteSpace(sub.Name))
                    {
                        topics.Add(sub.Name);
                    }
                }
            }
        }

        _activeTopics = topics;

        CleanupLegacyMovieAndAccessibilityDirectories(rootPath);

        if (topics.Count == 0)
        {
            _logger.LogInformation("No topics configured for virtual library sync; cleaning up stale virtual files.");
            VirtualLibraryCleaner.CleanupDisabledVirtualLibrary(config, _logger, cancellationToken);
            return 0;
        }

        var totalItems = 0;
        var index = 0;

        foreach (var topic in topics)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;
            progress?.Report((double)index / topics.Count * 100);

            try
            {
                var synced = await SyncTopicAsync(topic, rootPath, cancellationToken).ConfigureAwait(false);
                totalItems += synced;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to sync virtual library topic '{Topic}'.", topic);
            }
        }

        if (totalItems > 0 && config.VirtualLibrary.AutoTriggerLibraryScan && _libraryManager != null)
        {
            using var coordinator = new FaserF.Jellyfin.Common.Library.DebouncedRefreshCoordinator(_libraryManager, logger: _logger);
            coordinator.ReportChangedPath(rootPath);
            await coordinator.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        return totalItems;
    }

}
