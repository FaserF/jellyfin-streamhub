using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Services;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

/// <summary>
/// Enforces normalized exclusion matching, disk pruning of excluded folders,
/// and retroactive deduplication of multi-version .strm files.
/// </summary>
internal static partial class ConsumetLibraryHygieneHelper
{
    private static readonly Regex SeasonEpisodeRx = new(@"S0*(?<s>\d+)E0*(?<e>\d+)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);

    internal static string NormalizeWords(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

    internal static bool IsExcludedMatch(IReadOnlyList<string> excludedTokens, params string?[] candidates)
    {
        if (excludedTokens.Count == 0)
        {
            return false;
        }

        foreach (var rawTok in excludedTokens)
        {
            if (string.IsNullOrWhiteSpace(rawTok))
            {
                continue;
            }

            var normTok = NormalizeToken(rawTok);
            var wordTok = NormalizeWords(rawTok);
            foreach (var cand in candidates)
            {
                if (string.IsNullOrWhiteSpace(cand))
                {
                    continue;
                }

                // Short single-word tokens (e.g. "nana", "1313") must match on word boundaries so "nana" never excludes "Banana Fish".
                if (normTok.Length <= 5 && !wordTok.Contains(' ', StringComparison.Ordinal))
                {
                    var paddedCand = $" {NormalizeWords(cand)} ";
                    if (!string.IsNullOrEmpty(wordTok) && paddedCand.Contains($" {wordTok} ", StringComparison.Ordinal))
                    {
                        return true;
                    }

                    continue;
                }

                if (cand.Contains(rawTok, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (normTok.Length >= 3 && NormalizeToken(cand).Contains(normTok, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static int PruneExcludedFolders(
        IEnumerable<string> roots,
        IReadOnlyList<string> excludedTokens,
        ILogger logger,
        Func<string, bool>? isProtected = null,
        Action<string, string, CanonicalTvRootHelper.SeriesIds?>? onDelete = null,
        bool dryRun = false)
    {
        if (excludedTokens.Count == 0)
        {
            return 0;
        }

        var removed = 0;
        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    if (!IsExcludedMatch(excludedTokens, name))
                    {
                        continue;
                    }

                    if (isProtected != null && isProtected(dir))
                    {
                        logger.LogInformation("Skipping excluded folder {Dir} because it is protected by a Seerr request.", dir);
                        continue;
                    }

                    var ids = CanonicalTvRootHelper.ReadSeriesIds(dir);
                    if (dryRun)
                    {
                        removed++;
                        logger.LogInformation("[DryRun] Would prune excluded folder {Dir} matching ConsumetExcludedShows.", dir);
                        continue;
                    }

                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        removed++;
                        onDelete?.Invoke(dir, "excluded", ids);
                        logger.LogInformation("Pruned excluded folder {Dir} matching ConsumetExcludedShows.", dir);
                    }
                    catch (IOException ex)
                    {
                        logger.LogDebug(ex, "Could not delete excluded folder {Dir}", dir);
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient filesystem errors
            }
        }

        return removed;
    }

    internal static int PruneOversizedSeries(IEnumerable<string> roots, int maxEpisodes, ILogger logger)
    {
        if (maxEpisodes <= 0)
        {
            return 0;
        }

        var removed = 0;
        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        var strmCount = Directory.EnumerateFiles(dir, "*.strm", SearchOption.AllDirectories)
                            .Count(f => !string.Equals(Path.GetFileName(f), "trailer.strm", StringComparison.OrdinalIgnoreCase));
                        if (strmCount <= maxEpisodes)
                        {
                            continue;
                        }

                        var hasRealVideo = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                            .Any(f => f.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
                                      f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                      f.EndsWith(".avi", StringComparison.OrdinalIgnoreCase));
                        if (hasRealVideo)
                        {
                            continue;
                        }

                        Directory.Delete(dir, recursive: true);
                        removed++;
                        logger.LogInformation("Pruned oversized .strm series {Dir} ({Count} > {Max} episodes).", dir, strmCount, maxEpisodes);
                    }
                    catch (IOException ex)
                    {
                        logger.LogDebug(ex, "Could not delete oversized series {Dir}", dir);
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient filesystem errors
            }
        }

        return removed;
    }

    private static readonly SemaphoreSlim HygieneLock = new(1, 1);
    private static readonly TimeSpan HygieneCooldown = TimeSpan.FromMinutes(10);
    private static DateTime _lastHygieneUtc = DateTime.MinValue;

    /// <summary>Resets hygiene cooldown state (for unit tests).</summary>
    internal static void ResetHygieneCooldownForTests() => _lastHygieneUtc = DateTime.MinValue;

    internal static int DeduplicateSeasonAndMovieStrms(
        IEnumerable<string> tvRoots,
        IEnumerable<string> movieRoots,
        bool enableMultiVersionFiles,
        ILogger logger,
        bool bypassCooldown = false)
    {
        if (enableMultiVersionFiles)
        {
            return 0;
        }

        if (!bypassCooldown && DateTime.UtcNow - _lastHygieneUtc < HygieneCooldown)
        {
            return 0;
        }

        if (!HygieneLock.Wait(0))
        {
            return 0;
        }

        try
        {
            if (!bypassCooldown && DateTime.UtcNow - _lastHygieneUtc < HygieneCooldown)
            {
                return 0;
            }

            var collapsed = 0;
            foreach (var tvRoot in tvRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var showDir in Directory.EnumerateDirectories(tvRoot))
                    {
                        foreach (var seasonDir in Directory.EnumerateDirectories(showDir, "Season *"))
                        {
                            collapsed += CollapseDuplicateStrmsInDir(seasonDir, isSeasonDir: true);
                        }
                        var showName = Path.GetFileName(showDir);
                        foreach (var spDir in Directory.EnumerateDirectories(showDir).Where(d => Path.GetFileName(d).Equals("Season 00", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(d).Equals("Specials", StringComparison.OrdinalIgnoreCase)))
                            collapsed += CollapseDuplicateSpecialStrms(spDir, showName, logger);
                    }
                }
                catch (IOException)
                {
                    // Ignore transient FUSE errors
                }
            }

            foreach (var movieRoot in movieRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var movieDir in Directory.EnumerateDirectories(movieRoot))
                    {
                        collapsed += CollapseDuplicateStrmsInDir(movieDir, isSeasonDir: false);
                    }
                }
                catch (IOException)
                {
                    // Ignore transient FUSE errors
                }
            }

            _lastHygieneUtc = DateTime.UtcNow;
            if (collapsed > 0)
            {
                logger.LogInformation("Library hygiene: collapsed {Count} duplicate multi-version/stale .strm files.", collapsed);
            }

            return collapsed;
        }
        finally
        {
            HygieneLock.Release();
        }
    }

}
