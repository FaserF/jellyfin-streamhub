using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers;

/// <summary>
/// Unified MediaSource provider routing dynamic stream versions across all anime providers.
/// Exposes adaptive HLS streams, clean vs burned CC versions, and multi-language dubs in Jellyfin client players.
/// </summary>
public class AnimeMediaSourceProvider : IMediaSourceProvider, IHasOrder
{
    private readonly IEnumerable<IAnimeStreamProvider> _providers;
    private readonly ILogger<AnimeMediaSourceProvider> _logger;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeMediaSourceProvider"/> class.
    /// </summary>
    public AnimeMediaSourceProvider(
        IEnumerable<IAnimeStreamProvider> providers,
        ILogger<AnimeMediaSourceProvider> logger,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _providers = providers;
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc />
    public int Order => -50;

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
    {
        if ((item is not Episode && item is not MediaBrowser.Controller.Entities.Movies.Movie) || string.IsNullOrWhiteSpace(item.Path))
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!config.OfferAllQualitiesInPlayer)
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var enabled = _providers.Where(p => p.IsEnabled(config)).ToArray();
        if (enabled.Length == 0)
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var tasks = enabled.Select(async provider =>
        {
            using var providerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            providerCts.CancelAfter(TimeSpan.FromMilliseconds(4000));
            try
            {
                var sources = await provider.GetMediaSourcesAsync(item, providerCts.Token).ConfigureAwait(false);
                var arr = sources?.ToArray() ?? Array.Empty<MediaSourceInfo>();
                foreach (var src in arr)
                {
                    if (!string.IsNullOrWhiteSpace(src.Path))
                    {
                        src.Path = RequestOriginRewriter.RewriteSelfHostedUrl(src.Path, _httpContextAccessor, config.PublicServerUrl);
                    }
                }

                return arr;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("MediaSources lookup timed out (4s) for provider {Provider}", provider.ProviderId);
                return Array.Empty<MediaSourceInfo>();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Error checking media sources for provider {Provider}", provider.ProviderId);
                return Array.Empty<MediaSourceInfo>();
            }
        });

        var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
        return batches.SelectMany(b => b).ToList();
    }

    /// <inheritdoc />
    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken) =>
        Task.FromResult<ILiveStream>(null!);
}
