using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

public sealed partial class DirectStrmMigrationService
{
    private static readonly Regex SeasonEpisodeRx = new(@"S(?<season>\d{1,3})E(?<ep>\d{1,4}(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EpisodeOnlyRx = new(@"\bE(?<ep>\d{1,4}(?:\.\d+)?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex YearSuffixRx = new(@"\s*\((?<year>\d{4})\)\s*$", RegexOptions.Compiled);
    private static readonly Regex SeasonDirRx = new(@"^Season\s+(?<num>\d{1,3})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "of", "and", "in", "on", "to", "for", "with"
    };

    internal static bool IsConsumetStrmUrl(string url) =>
        url.Contains("/AnimeKai/Stream/consumet/", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/StreamHub/Stream/consumet/", StringComparison.OrdinalIgnoreCase)
        || url.Contains("consumet-proxy", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/anime/hianime/watch", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/anime/hianime/stream/", StringComparison.OrdinalIgnoreCase);

    internal static decimal? ExtractEpisodeNumber(string filename)
    {
        var m = SeasonEpisodeRx.Match(filename);
        if (m.Success && decimal.TryParse(m.Groups["ep"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var sEp))
        {
            return sEp;
        }

        var m2 = EpisodeOnlyRx.Match(filename);
        return m2.Success && decimal.TryParse(m2.Groups["ep"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var ep)
            ? ep
            : null;
    }

    internal static string StripYear(string name) => YearSuffixRx.Replace(name, string.Empty).Trim();

    internal static (int? AniListId, decimal? Ep) ParseDirectAnimeParams(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return (null, null);
        }

        int? id = null;
        decimal? ep = null;
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            var val = Uri.UnescapeDataString(kv[1]);
            if (string.Equals(kv[0], "aniListId", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedId))
            {
                id = parsedId;
            }
            else if (string.Equals(kv[0], "ep", StringComparison.OrdinalIgnoreCase) && decimal.TryParse(val, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedEp))
            {
                ep = parsedEp;
            }
        }

        return (id, ep);
    }

    internal static Anime? PickBestMatch(string query, IReadOnlyList<Anime> items)
    {
        if (items.Count == 0 || string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        static string FoldUnicode(string s) => s
            .Replace("½", "12", StringComparison.Ordinal)
            .Replace("¼", "14", StringComparison.Ordinal)
            .Replace("¾", "34", StringComparison.Ordinal)
            .Replace("_", " ", StringComparison.Ordinal);

        static string Norm(string s) => Regex.Replace(FoldUnicode(s).ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);

        static HashSet<string> SignificantTokens(string s)
        {
            var folded = Regex.Replace(FoldUnicode(s).ToLowerInvariant(), @"[^a-z0-9]+", " ");
            return folded
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length > 0 && !StopWords.Contains(t))
                .ToHashSet(StringComparer.Ordinal);
        }

        var q = Norm(query);
        foreach (var item in items)
        {
            if (Norm(item.Title) == q || item.Aliases.Any(a => Norm(a) == q))
            {
                return item;
            }
        }

        var qTokens = SignificantTokens(query);
        Anime? bestTokenMatch = null;
        var bestScore = 0.0;
        foreach (var item in items)
        {
            foreach (var title in item.Aliases.Prepend(item.Title))
            {
                var tNorm = Norm(title);
                if (tNorm.Length > 0 && q.Length > 0 && (tNorm.Contains(q, StringComparison.Ordinal) || q.Contains(tNorm, StringComparison.Ordinal)))
                {
                    if (tNorm.Length == q.Length || Math.Min(tNorm.Length, q.Length) / (double)Math.Max(tNorm.Length, q.Length) >= 0.7)
                    {
                        return item;
                    }
                }

                if (qTokens.Count == 0) continue;
                var tTokens = SignificantTokens(title);
                if (tTokens.Count == 0) continue;
                var intersection = qTokens.Count(tTokens.Contains);
                if (intersection == 0) continue;
                var union = qTokens.Count + tTokens.Count - intersection;
                var jaccard = intersection / (double)union;
                if (jaccard > bestScore)
                {
                    bestScore = jaccard;
                    bestTokenMatch = item;
                }
            }
        }

        return bestScore >= 0.75 ? bestTokenMatch : null;
    }

    private async Task PurgeSkewedCacheAsync(string cacheDir, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(cacheDir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(cacheDir, "*.mkv"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await MkvDualAudioHelper.ValidateMkvVideoDurationAsync(file, null, logger, cancellationToken).ConfigureAwait(false))
            {
                try { File.Delete(file); } catch (IOException) { /* busy */ }
            }
        }
    }

    private static string? ExtractBaseOrigin(string existingUrl, string? configuredPublicUrl)
    {
        if (!string.IsNullOrWhiteSpace(configuredPublicUrl))
        {
            return configuredPublicUrl.TrimEnd('/');
        }

        return Uri.TryCreate(existingUrl, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;
    }
}
