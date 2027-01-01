using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.StreamHub.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Jellyfin.Data.Enums;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers;

/// <summary>
/// Base local metadata provider reading AnimeKai NFO files directly.
/// </summary>
public abstract class AbstractAnimeKaiLocalProvider<TItem> : ILocalMetadataProvider<TItem>, IHasItemChangeMonitor, IHasOrder
    where TItem : BaseItem, new()
{
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AbstractAnimeKaiLocalProvider{TItem}"/> class.
    /// </summary>
    protected AbstractAnimeKaiLocalProvider(ILogger logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Anime Kai & Fan-Edits (Local NFO)";

    /// <inheritdoc />
    public int Order => IsAnimeMultiSourceActive(null) ? 100 : 0;

    internal static bool IsAnimeMultiSourceInstalled() =>
        AppDomain.CurrentDomain.GetAssemblies().Any(a =>
        {
            var name = a.GetName().Name;
            return !string.IsNullOrEmpty(name) && name.Contains("AnimeMultiSource", StringComparison.OrdinalIgnoreCase);
        });

    internal static bool IsFanEditPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        (path.Contains("One Pace", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("OnePace", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("Naruto Kai", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("NarutoKai", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("Bleach Kai", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("BleachKai", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("[Arc ", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("[The Perfect Run]", StringComparison.OrdinalIgnoreCase));

    internal static bool IsGapFillOrEnDubPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        (path.Contains(AnimeGapFillService.FillTag, StringComparison.OrdinalIgnoreCase) ||
         path.Contains(AnimeGapFillService.EnDubTag, StringComparison.OrdinalIgnoreCase));

    internal static bool IsAnimeMultiSourceActive(string? path)
    {
        var prefer = Configuration.PluginConfigurationDefaults.PreferAnimeMultiSource(Plugin.Instance?.Configuration);
        return prefer && !IsFanEditPath(path) && !IsGapFillOrEnDubPath(path) && IsAnimeMultiSourceInstalled();
    }

    /// <inheritdoc />
    public bool HasChanged(BaseItem item, IDirectoryService directoryService)
    {
        var nfoPath = AnimeKaiNfoReader.ResolveNfoPath(item.Path, typeof(TItem));
        return nfoPath != null && File.GetLastWriteTimeUtc(nfoPath) > item.DateLastSaved;
    }

    /// <inheritdoc />
    public Task<MetadataResult<TItem>> GetMetadata(ItemInfo info, IDirectoryService directoryService, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<TItem>();
        var nfoPath = AnimeKaiNfoReader.ResolveNfoPath(info.Path, typeof(TItem));
        if (string.IsNullOrWhiteSpace(nfoPath))
        {
            return Task.FromResult(result);
        }

        try
        {
            var item = new TItem();
            if (AnimeKaiNfoReader.ApplyNfoToItem(item, nfoPath))
            {
                if (IsAnimeMultiSourceActive(info.Path))
                {
                    // Yield primary metadata fields to AnimeMultiSource; only pass ProviderIds as helpful lookup hints without locking.
                    var hinted = new TItem();
                    foreach (var kv in item.ProviderIds)
                    {
                        hinted.ProviderIds[kv.Key] = kv.Value;
                    }
                    if (item is Episode srcEp && hinted is Episode dstEp)
                    {
                        dstEp.ParentIndexNumber = srcEp.ParentIndexNumber;
                        dstEp.IndexNumber = srcEp.IndexNumber;
                    }
                    else if (item is Season srcSeason && hinted is Season dstSeason)
                    {
                        dstSeason.IndexNumber = srcSeason.IndexNumber;
                    }

                    hinted.IsLocked = false;
                    result.Item = hinted;
                    result.HasMetadata = hinted.ProviderIds.Count > 0 ||
                        (hinted is Episode he && (he.ParentIndexNumber.HasValue || he.IndexNumber.HasValue)) ||
                        (hinted is Season hs && hs.IndexNumber.HasValue);
                }
                else
                {
                    result.Item = item;
                    result.HasMetadata = true;
                }
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _logger.LogDebug(ex, "AnimeKai LocalNFO: NFO disappeared before read at {Path}", nfoPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AnimeKai LocalNFO: Failed to parse NFO at {Path}", nfoPath);
        }

        return Task.FromResult(result);
    }
}

/// <summary>
/// Local metadata provider for AnimeKai Series (tvshow.nfo).
/// </summary>
public sealed class AnimeKaiLocalSeriesProvider : AbstractAnimeKaiLocalProvider<Series>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeKaiLocalSeriesProvider"/> class.
    /// </summary>
    public AnimeKaiLocalSeriesProvider(ILogger<AnimeKaiLocalSeriesProvider> logger) : base(logger) { }
}

/// <summary>
/// Local metadata provider for AnimeKai Seasons (season.nfo).
/// </summary>
public sealed class AnimeKaiLocalSeasonProvider : AbstractAnimeKaiLocalProvider<Season>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeKaiLocalSeasonProvider"/> class.
    /// </summary>
    public AnimeKaiLocalSeasonProvider(ILogger<AnimeKaiLocalSeasonProvider> logger) : base(logger) { }
}

/// <summary>
/// Local metadata provider for AnimeKai Episodes (episode.nfo).
/// </summary>
public sealed class AnimeKaiLocalEpisodeProvider : AbstractAnimeKaiLocalProvider<Episode>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeKaiLocalEpisodeProvider"/> class.
    /// </summary>
    public AnimeKaiLocalEpisodeProvider(ILogger<AnimeKaiLocalEpisodeProvider> logger) : base(logger) { }
}

/// <summary>
/// Local metadata provider for AnimeKai Movies (movie.nfo).
/// </summary>
public sealed class AnimeKaiLocalMovieProvider : AbstractAnimeKaiLocalProvider<Movie>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeKaiLocalMovieProvider"/> class.
    /// </summary>
    public AnimeKaiLocalMovieProvider(ILogger<AnimeKaiLocalMovieProvider> logger) : base(logger) { }
}
