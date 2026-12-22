using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Dexter;

/// <summary>
/// Synchronizes subscribed items, Seerr requests, and curated dexter.pw homepage recommendations
/// into a dedicated Jellyfin library using lazy signed .strm pointers.
/// </summary>
public sealed class DexterSyncService(
    DexterSource dexterSource,
    DexterLibraryService libraryService,
    TmdbCatalog tmdbCatalog,
    ILogger<DexterSyncService> logger)
{
    public async Task<int> SyncAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var streaming = config.Streaming;
        if (!streaming.EnableDexter || !streaming.EnableDexterLibrarySync)
        {
            return 0;
        }

        if (!TmdbCatalog.HasKey)
        {
            logger.LogWarning("Dexter library sync skipped: TmdbApiKey is required to resolve metadata and episodes.");
            return 0;
        }

        var (moviesRoot, tvRoot) = await libraryService.EnsureDedicatedLibraryAsync(streaming, cancellationToken).ConfigureAwait(false);
        var targets = new Dictionary<(FilmKind Kind, int Id), string>();

        foreach (var entry in ParseSubscribedItems(streaming.DexterSubscribedItems))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.TmdbId.HasValue)
            {
                targets[(entry.Kind ?? FilmKind.Movie, entry.TmdbId.Value)] = entry.Raw;
                continue;
            }

            var search = await tmdbCatalog.BrowseAsync("search", 1, cancellationToken, entry.Raw).ConfigureAwait(false);
            var first = search.Items.FirstOrDefault(f => entry.Kind is null || f.Kind == entry.Kind);
            if (first is not null)
            {
                targets[(first.Kind, first.Id)] = first.Title;
            }
        }

        if (streaming.EnableDexterTrending)
        {
            var limit = Math.Clamp(streaming.DexterTrendingLimit, 1, 100);
            try
            {
                var featured = await dexterSource.GetFeaturedRecommendationsAsync(cancellationToken).ConfigureAwait(false);
                if (featured.Count > 0)
                {
                    streaming.DexterLastOnlineUtc = DateTime.UtcNow;
                }
                foreach (var item in featured.Take(limit))
                {
                    targets.TryAdd((item.Kind, item.TmdbId), item.Title);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Dexter featured recommendations fetch failed; continuing with subscriptions only.");
                if (streaming.EnableUnavailableMediaCleanup &&
                    streaming.UnavailableCleanupGraceDays > 0 &&
                    streaming.DexterLastOnlineUtc.HasValue &&
                    (DateTime.UtcNow - streaming.DexterLastOnlineUtc.Value).TotalDays >= streaming.UnavailableCleanupGraceDays)
                {
                    var purged = PurgeRootDirectories(moviesRoot, tvRoot);
                    if (purged > 0)
                    {
                        logger.LogWarning("Dexter unreachable for >= {Days} days; purged {Count} stale directories.", streaming.UnavailableCleanupGraceDays, purged);
                    }
                    return 0;
                }
            }
        }

        var synced = 0;
        foreach (var ((kind, tmdbId), label) in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (kind == FilmKind.Movie && !streaming.DexterSyncMovies)
            {
                continue;
            }

            if (kind == FilmKind.Tv && !streaming.DexterSyncTv)
            {
                continue;
            }

            try
            {
                var film = await tmdbCatalog.GetAsync(kind, tmdbId, cancellationToken).ConfigureAwait(false);
                synced += kind == FilmKind.Movie
                    ? await ProvisionMovieAsync(config, moviesRoot, film, cancellationToken).ConfigureAwait(false)
                    : await ProvisionTvShowAsync(config, tvRoot, film, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Dexter sync skipped {Kind} {Id} ({Label})", kind, tmdbId, label);
            }
        }

        logger.LogInformation("Dexter library sync finished: provisioned {Count} .strm entries across {Targets} titles.", synced, targets.Count);
        return synced;
    }

    public static IReadOnlyList<(FilmKind? Kind, int? TmdbId, string Raw)> ParseSubscribedItems(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var results = new List<(FilmKind? Kind, int? TmdbId, string Raw)>();
        foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.StartsWith("movie:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(token[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var movieId) && movieId > 0)
            {
                results.Add((FilmKind.Movie, movieId, token));
            }
            else if (token.StartsWith("tv:", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(token[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var tvId) && tvId > 0)
            {
                results.Add((FilmKind.Tv, tvId, token));
            }
            else
            {
                results.Add((null, null, token));
            }
        }

        return results;
    }

    private async Task<int> ProvisionMovieAsync(PluginConfiguration config, string moviesRoot, Film film, CancellationToken ct)
    {
        if (HasLocalRealVideo("movies", film.Title))
        {
            logger.LogDebug("Dexter sync skipped movie '{Title}' (TMDB {Id}): local real video already exists.", film.Title, film.Id);
            return 0;
        }

        var videos = await dexterSource.ResolveAsync(film, null, null, ct).ConfigureAwait(false);
        var title = SanitizeFileName(film.Title);
        var folderName = film.Year.HasValue ? $"{title} ({film.Year.Value}) [tmdbid-{film.Id}]" : $"{title} [tmdbid-{film.Id}]";
        var movieDir = Path.Combine(moviesRoot, folderName);
        if (videos.Count == 0)
        {
            if (config.Streaming.EnableUnavailableMediaCleanup && Directory.Exists(movieDir))
            {
                try { Directory.Delete(movieDir, recursive: true); } catch { /* ignore */ }
            }
            return 0;
        }

        Directory.CreateDirectory(movieDir);

        var strmPath = Path.Combine(movieDir, $"{folderName}.strm");
        if (!File.Exists(strmPath))
        {
            var url = BuildSignedDirectFilmUrl(config, FilmKind.Movie, film.Id, null, null);
            await File.WriteAllTextAsync(strmPath, url, ct).ConfigureAwait(false);
        }

        var nfoPath = Path.Combine(movieDir, $"{folderName}.nfo");
        if (!File.Exists(nfoPath))
        {
            var yearXml = film.Year.HasValue ? $"  <year>{film.Year.Value}</year>\n" : string.Empty;
            var nfo = $"<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<movie>\n  <title>{SecurityElement.Escape(film.Title)}</title>\n{yearXml}  <tmdbid>{film.Id}</tmdbid>\n</movie>\n";
            await File.WriteAllTextAsync(nfoPath, nfo, ct).ConfigureAwait(false);
        }

        return 1;
    }

    private async Task<int> ProvisionTvShowAsync(PluginConfiguration config, string tvRoot, Film film, CancellationToken ct)
    {
        if (HasLocalRealVideo("tv", film.Title))
        {
            logger.LogDebug("Dexter sync skipped TV series '{Title}' (TMDB {Id}): local real video already exists.", film.Title, film.Id);
            return 0;
        }

        var seasons = await tmdbCatalog.SeasonsAsync(film.Id, ct).ConfigureAwait(false);
        if (seasons.Count == 0)
        {
            return 0;
        }

        var title = SanitizeFileName(film.Title);
        var folderName = film.Year.HasValue ? $"{title} ({film.Year.Value}) [tmdbid-{film.Id}]" : $"{title} [tmdbid-{film.Id}]";
        var showDir = Path.Combine(tvRoot, folderName);
        Directory.CreateDirectory(showDir);

        var nfoPath = Path.Combine(showDir, "tvshow.nfo");
        if (!File.Exists(nfoPath))
        {
            var yearXml = film.Year.HasValue ? $"  <year>{film.Year.Value}</year>\n" : string.Empty;
            var nfo = $"<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<tvshow>\n  <title>{SecurityElement.Escape(film.Title)}</title>\n{yearXml}  <tmdbid>{film.Id}</tmdbid>\n</tvshow>\n";
            await File.WriteAllTextAsync(nfoPath, nfo, ct).ConfigureAwait(false);
        }

        var count = 0;
        foreach (var season in seasons)
        {
            ct.ThrowIfCancellationRequested();
            var episodes = await tmdbCatalog.EpisodesAsync(film.Id, season.Number, ct).ConfigureAwait(false);
            if (episodes.Count == 0)
            {
                continue;
            }

            // Probe first episode of the season to confirm dexter.pw carries this season before writing .strm files.
            var firstCheck = await dexterSource.ResolveAsync(film, season.Number, episodes[0].Number, ct).ConfigureAwait(false);
            if (firstCheck.Count == 0)
            {
                continue;
            }

            var seasonDir = Path.Combine(showDir, $"Season {season.Number:D2}");
            Directory.CreateDirectory(seasonDir);

            foreach (var ep in episodes)
            {
                var strmPath = Path.Combine(seasonDir, $"{title} - S{season.Number:D2}E{ep.Number:D2}.strm");
                if (!File.Exists(strmPath))
                {
                    var url = BuildSignedDirectFilmUrl(config, FilmKind.Tv, film.Id, season.Number, ep.Number);
                    await File.WriteAllTextAsync(strmPath, url, ct).ConfigureAwait(false);
                    count++;
                }
            }
        }

        return count;
    }

    private static readonly HashSet<string> LocalVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm"
    };

    internal static bool HasLocalRealVideo(string mediaSubdir, string title, IEnumerable<string>? extraRoots = null)
    {
        var targetKey = NormalizeLocalTitleKey(title);
        if (string.IsNullOrWhiteSpace(targetKey))
        {
            return false;
        }

        var roots = extraRoots ?? new[]
        {
            $"/data/merged/{mediaSubdir}",
            $"/data/{mediaSubdir}"
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            foreach (var dir in Directory.GetDirectories(root))
            {
                if (!string.Equals(NormalizeLocalTitleKey(Path.GetFileName(dir)), targetKey, StringComparison.Ordinal))
                {
                    continue;
                }

                if (Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Any(f => LocalVideoExtensions.Contains(Path.GetExtension(f))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string NormalizeLocalTitleKey(string rawName)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(rawName, @"\s*\[[^\]]+\]", string.Empty);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(?:\s*\(\d{4}\))+\s*$", string.Empty);
        return System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
    }

    public static string BuildSignedDirectFilmUrl(PluginConfiguration config, FilmKind kind, int tmdbId, int? season, int? episode)
    {
        var pubBase = string.IsNullOrWhiteSpace(config.PublicServerUrl)
            ? "http://127.0.0.1:8096"
            : config.PublicServerUrl.TrimEnd('/');
        var kindStr = kind == FilmKind.Tv ? "tv" : "movie";
        var epKey = kind == FilmKind.Movie ? "movie" : $"{season ?? 1}:{episode ?? 1}";
        var exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
        var path = kind == FilmKind.Movie
            ? $"/StreamHub/DirectStream/film?tmdbId={tmdbId}&kind=movie&provider=dexter&exp={exp}"
            : $"/StreamHub/DirectStream/film?tmdbId={tmdbId}&kind=tv&season={season ?? 1}&ep={episode ?? 1}&provider=dexter&exp={exp}";

        if (string.IsNullOrWhiteSpace(config.StreamSigningSecret))
        {
            return $"{pubBase}{path}";
        }

        var payload = $"direct-film:{epKey}:{tmdbId}:{exp}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(config.StreamSigningSecret));
        var sig = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        return $"{pubBase}{path}&sig={sig}";
    }

    private static int PurgeRootDirectories(params string[] roots)
    {
        var count = 0;
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                    count++;
                }
                catch
                {
                    // Ignore transient lock
                }
            }
        }
        return count;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }
}
