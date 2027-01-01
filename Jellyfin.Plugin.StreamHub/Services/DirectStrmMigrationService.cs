using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public sealed record DirectMigrationEntry(
    string Title,
    string Folder,
    int? AniListId,
    string? MatchedTitle,
    string? SourceProvider,
    int FilesAffected,
    string Status,
    string Reason);

public sealed record DirectMigrationReport(
    bool DryRun,
    int ScannedConsumetFiles,
    int ConvertedFiles,
    int KeptConsumetFiles,
    IReadOnlyList<DirectMigrationEntry> Entries);

/// <summary>
/// Audits existing Consumet .strm files and selectively migrates only titles verified to resolve natively
/// via AniList + direct anime sources (HiAnime, AnimeGG, AnimeHeaven). Everything else stays on Consumet.
/// </summary>
public sealed partial class DirectStrmMigrationService(
    AniListCatalog aniList,
    SourceRegistry sourceRegistry,
    ILogger<DirectStrmMigrationService> logger)
{
    public async Task<DirectMigrationReport> MigrateConsumetToDirectAsync(
        PluginConfiguration config,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? config.DedicatedStoragePath : "/data/animekai";
        var tvRoot = AnimeStorageLinker.ResolveTvStorageRoot(storageRoot);
        var moviesRoot = AnimeStorageLinker.ResolveMoviesStorageRoot(storageRoot);

        var entries = new List<DirectMigrationEntry>();
        var scanned = 0;
        var converted = 0;
        var kept = 0;

        var tvRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config);

        foreach (var currentTvRoot in tvRoots)
        {
            foreach (var showDir in Directory.EnumerateDirectories(currentTvRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var showName = Path.GetFileName(showDir);
                var seasonDirs = Directory.EnumerateDirectories(showDir)
                    .Where(d => SeasonDirRx.IsMatch(Path.GetFileName(d)))
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var targetFolders = seasonDirs.Count > 0 ? seasonDirs : [showDir];
                foreach (var folder in targetFolders)
                {
                    var folderName = Path.GetFileName(folder);
                    var seasonMatch = SeasonDirRx.Match(folderName);
                    var seasonNum = seasonMatch.Success ? int.Parse(seasonMatch.Groups["num"].Value, CultureInfo.InvariantCulture) : 1;
                    if (seasonNum == 0)
                    {
                        continue; // Keep Season 00 specials untouched
                    }

                    var queryTitle = seasonNum > 1 ? $"{StripYear(showName)} Season {seasonNum}" : StripYear(showName);
                    var result = await ProcessFolderAsync(
                        showName,
                        folder,
                        queryTitle,
                        isMovie: false,
                        config,
                        dryRun,
                        cancellationToken).ConfigureAwait(false);
                    if (result is null)
                    {
                        continue;
                    }

                    scanned += result.FilesAffected;
                    if (result.Status is "Converted" or "Eligible")
                    {
                        converted += result.FilesAffected;
                    }
                    else
                    {
                        kept += result.FilesAffected;
                    }

                    entries.Add(result);
                }
            }
        }

        if (Directory.Exists(moviesRoot))
        {
            foreach (var movieDir in Directory.EnumerateDirectories(moviesRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var movieName = Path.GetFileName(movieDir);
                var result = await ProcessFolderAsync(
                    movieName,
                    movieDir,
                    StripYear(movieName),
                    isMovie: true,
                    config,
                    dryRun,
                    cancellationToken).ConfigureAwait(false);
                if (result is null)
                {
                    continue;
                }

                scanned += result.FilesAffected;
                if (result.Status is "Converted" or "Eligible")
                {
                    converted += result.FilesAffected;
                }
                else
                {
                    kept += result.FilesAffected;
                }

                entries.Add(result);
            }
        }

        return new DirectMigrationReport(dryRun, scanned, converted, kept, entries);
    }

    private async Task<DirectMigrationEntry?> ProcessFolderAsync(
        string displayTitle,
        string folder,
        string queryTitle,
        bool isMovie,
        PluginConfiguration config,
        bool dryRun,
        CancellationToken ct)
    {
        var consumetFiles = Directory.EnumerateFiles(folder, "*.strm", SearchOption.TopDirectoryOnly)
            .Where(f => !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase))
            .Select(f => (Path: f, Url: File.ReadAllText(f).Trim()))
            .Where(x => IsConsumetStrmUrl(x.Url))
            .ToList();

        if (consumetFiles.Count == 0)
        {
            return null;
        }

        var parsedFiles = new List<(string Path, string Url, decimal Ep)>();
        foreach (var file in consumetFiles)
        {
            var ep = isMovie ? 1m : ExtractEpisodeNumber(Path.GetFileNameWithoutExtension(file.Path));
            if (ep is null or <= 0)
            {
                return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", "Could not parse episode numbers cleanly.");
            }

            parsedFiles.Add((file.Path, file.Url, ep.Value));
        }

        if (!config.Streaming.EnableStreamingChannels || !SourceRegistry.AnyEnabled)
        {
            return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", "Direct anime sources are disabled.");
        }

        try
        {
            CatalogPage? search = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(attempt == 0 ? TimeSpan.FromMilliseconds(1500) : TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
                try
                {
                    search = await aniList.BrowseAsync("search", 1, ct, queryTitle).ConfigureAwait(false);
                    break;
                }
                catch (RateLimitedException ex) when (attempt < 2)
                {
                    logger.LogDebug("DirectStrmMigration rate-limited for {Title} (attempt {Attempt}/3); backing off: {Msg}", displayTitle, attempt + 1, ex.Message);
                }
            }
            if (search is null)
            {
                return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", "Rate-limited after retries.");
            }
            var candidate = PickBestMatch(queryTitle, search.Items);
            if (candidate is null)
            {
                return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", "No confident AniList title match.");
            }

            var matches = await sourceRegistry.SearchAsync(candidate, ct).ConfigureAwait(false);
            foreach (var m in matches.Where(x => x.Titles.Count > 0))
            {
                try
                {
                    var exactTitle = m.Titles.FirstOrDefault(t => SourceRegistry.IsExact(t, candidate)) ?? m.Titles[0];
                    var key = SourceRegistry.Key(m.Id, exactTitle.Id);
                    using var verifyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    verifyCts.CancelAfter(TimeSpan.FromSeconds(15));
                    var eps = await sourceRegistry.EpisodesAsync(key, candidate, verifyCts.Token).ConfigureAwait(false);
                    var available = eps.Select(e => e.Number).ToHashSet();
                    var matchingFiles = parsedFiles.Where(p => available.Contains(p.Ep)).ToList();
                    if (matchingFiles.Count == 0)
                    {
                        continue;
                    }

                    // Live verify first matching episode resolves to at least one playable video URL
                    var firstEp = eps.First(e => e.Number == matchingFiles[0].Ep);
                    var firstKey = SourceRegistry.Key(m.Id, firstEp.Id);
                    var playback = await sourceRegistry.ResolveWithFallbackAsync(candidate, firstEp.Number, firstKey, verifyCts.Token).ConfigureAwait(false);
                    if (playback.Videos.Count == 0)
                    {
                        continue;
                    }

                    if (!dryRun)
                    {
                        foreach (var pf in matchingFiles)
                        {
                            var pubOverride = ExtractBaseOrigin(pf.Url, config.PublicServerUrl);
                            var directUrl = DirectArrHelper.BuildSignedDirectAnimeUrl(config, candidate.Id, pf.Ep, pubOverride);
                            await File.WriteAllTextAsync(pf.Path, directUrl, ct).ConfigureAwait(false);
                        }
                    }

                    var partialNote = matchingFiles.Count < parsedFiles.Count
                        ? $" (partial: {matchingFiles.Count}/{parsedFiles.Count}; remaining kept on Consumet)"
                        : string.Empty;
                    logger.LogInformation("DirectStrmMigration ({DryRun}): {Title} -> AniList {Id} ({Matched}) via {Source}, {Count}/{Total} files",
                        dryRun ? "DryRun" : "Converted", displayTitle, candidate.Id, candidate.Title, m.Name, matchingFiles.Count, parsedFiles.Count);

                    return new DirectMigrationEntry(
                        displayTitle,
                        folder,
                        candidate.Id,
                        candidate.Title,
                        m.Name,
                        matchingFiles.Count,
                        dryRun ? "Eligible" : "Converted",
                        $"Verified live playback via {m.Name}{partialNote}");
                }
                catch (RateLimitedException ex)
                {
                    logger.LogDebug("DirectStrmMigration lookup paused (rate-limited) for {Title}: {Msg}", displayTitle, ex.Message);
                    return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", ex.Message);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Native check failed on {Site} for {Title}", m.Name, displayTitle);
                }
            }

            return new DirectMigrationEntry(displayTitle, folder, candidate.Id, candidate.Title, null, consumetFiles.Count, "KeptConsumet", "Native sources missing full episode match or stream resolution.");
        }
        catch (RateLimitedException ex)
        {
            logger.LogDebug("DirectStrmMigration lookup paused (rate-limited) for {Title}: {Msg}", displayTitle, ex.Message);
            return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "DirectStrmMigration lookup failed for {Title}", displayTitle);
            return new DirectMigrationEntry(displayTitle, folder, null, null, null, consumetFiles.Count, "KeptConsumet", ex.Message);
        }
    }

    public async Task<DirectMigrationReport> AuditAndRepairDirectStrmsAsync(
        PluginConfiguration config,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var storageRoot = !string.IsNullOrWhiteSpace(config.DedicatedStoragePath) ? config.DedicatedStoragePath : "/data/animekai";
        var tvRoots = CanonicalTvRootHelper.GetLocalHygieneTvRoots(config);
        var entries = new List<DirectMigrationEntry>();
        var scanned = 0;
        var repaired = 0;
        var okCount = 0;

        if (!dryRun)
        {
            await PurgeSkewedCacheAsync("/tmp/animekai-direct-cache", cancellationToken).ConfigureAwait(false);
            await PurgeSkewedCacheAsync("/tmp/animekai-consumet-cache", cancellationToken).ConfigureAwait(false);
        }

        foreach (var tvRoot in tvRoots)
        {
            foreach (var showDir in Directory.EnumerateDirectories(tvRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var showName = Path.GetFileName(showDir);
                var showIds = CanonicalTvRootHelper.ReadSeriesIds(showDir);
                int? nfoAniListId = int.TryParse(showIds.AniListId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedAniId) && parsedAniId > 0
                    ? parsedAniId
                    : null;

                var seasonDirs = Directory.EnumerateDirectories(showDir)
                    .Where(d => SeasonDirRx.IsMatch(Path.GetFileName(d)))
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var targetDirs = seasonDirs.Count > 0 ? seasonDirs : [showDir];
                foreach (var seasonDir in targetDirs)
                {
                    var seasonMatch = SeasonDirRx.Match(Path.GetFileName(seasonDir));
                    var seasonNum = seasonMatch.Success ? int.Parse(seasonMatch.Groups["num"].Value, CultureInfo.InvariantCulture) : 1;
                    if (seasonNum == 0)
                    {
                        continue;
                    }

                    var directFiles = Directory.EnumerateFiles(seasonDir, "*.strm", SearchOption.TopDirectoryOnly)
                        .Where(f => !f.EndsWith("-trailer.strm", StringComparison.OrdinalIgnoreCase))
                        .Select(f => (Path: f, Url: File.ReadAllText(f).Trim()))
                        .Where(x => x.Url.Contains("/StreamHub/DirectStream/anime", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (directFiles.Count == 0)
                    {
                        continue;
                    }

                    scanned += directFiles.Count;
                    var queryTitle = seasonNum > 1 ? $"{StripYear(showName)} Season {seasonNum}" : StripYear(showName);
                    Anime? candidate = null;
                    if (seasonNum == 1 && nfoAniListId.HasValue)
                    {
                        try
                        {
                            candidate = await aniList.GetAsync(nfoAniListId.Value, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogDebug(ex, "AniList ID lookup failed for {Show} ({Id}), falling back to title search", showName, nfoAniListId.Value);
                        }
                    }

                    if (candidate is null)
                    {
                        var search = await aniList.BrowseAsync("search", 1, cancellationToken, queryTitle).ConfigureAwait(false);
                        candidate = PickBestMatch(queryTitle, search.Items);
                    }

                    if (candidate is null)
                    {
                        okCount += directFiles.Count;
                        continue;
                    }

                    var folderRepaired = 0;
                    foreach (var file in directFiles)
                    {
                        var fileEp = ExtractEpisodeNumber(Path.GetFileNameWithoutExtension(file.Path));
                        if (fileEp is null or <= 0)
                        {
                            okCount++;
                            continue;
                        }

                        var (urlId, urlEp) = ParseDirectAnimeParams(file.Url);
                        var needsRepair = urlId != candidate.Id || urlEp != fileEp.Value;
                        if (!needsRepair)
                        {
                            okCount++;
                            continue;
                        }

                        if (!dryRun)
                        {
                            var pubOverride = ExtractBaseOrigin(file.Url, config.PublicServerUrl);
                            var fixedUrl = DirectArrHelper.BuildSignedDirectAnimeUrl(config, candidate.Id, fileEp.Value, pubOverride);
                            await File.WriteAllTextAsync(file.Path, fixedUrl, cancellationToken).ConfigureAwait(false);
                        }

                        folderRepaired++;
                        repaired++;
                    }

                    if (folderRepaired > 0)
                    {
                        entries.Add(new DirectMigrationEntry(
                            showName,
                            seasonDir,
                            candidate.Id,
                            candidate.Title,
                            "DirectStream",
                            folderRepaired,
                            dryRun ? "Eligible" : "Converted",
                            $"Repaired {folderRepaired} DirectStream .strm URL(s) to AniList {candidate.Id}"));
                    }
                }
            }
        }

        return new DirectMigrationReport(dryRun, scanned, repaired, okCount, entries);
    }
}
