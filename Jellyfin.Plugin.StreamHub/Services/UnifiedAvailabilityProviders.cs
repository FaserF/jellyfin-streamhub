using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Additional provider adapters (Emby profiles, upgrade ranking) for <see cref="UnifiedAvailabilityService"/>.
/// </summary>
internal static class UnifiedAvailabilityProviders
{
    private static IReadOnlyList<string> GetEmbyRoots()
    {
        var envRoot = Environment.GetEnvironmentVariable("EMBY_PROFILES_DIR");
        return !string.IsNullOrWhiteSpace(envRoot)
            ? [envRoot.Trim(), "/data/emby/profiles"]
            : ["/data/emby/profiles"];
    }

    internal static int ComputeUpgradeRank(
        IReadOnlyList<string> qualities,
        bool hasDub,
        bool hasSub,
        IEnumerable<string>? audioLanguages = null)
    {
        var baseRank = qualities.Select(RankSingleQuality).DefaultIfEmpty(0).Max();
        var langList = audioLanguages?.ToList() ?? new List<string>();
        if (langList.Count == 0)
        {
            if (hasDub)
            {
                langList.Add("en");
            }

            if (hasSub)
            {
                langList.Add("ja");
            }
        }

        var langTier = AnimeQualityComparer.ComputeAnimeLanguageTier(langList, hasSub);
        return baseRank + (langTier * 4);
    }

    internal static bool IsUpgradeOver(
        SourceAvailabilityMatch candidate,
        string? currentQuality,
        bool currentHasDub,
        bool currentIsStrm = false)
    {
        if (!candidate.Available)
        {
            return false;
        }

        var currentQualities = string.IsNullOrWhiteSpace(currentQuality) ? Array.Empty<string>() : new[] { currentQuality };
        var currentRank = ComputeUpgradeRank(currentQualities, currentHasDub, hasSub: true);
        var candidateRank = ComputeUpgradeRank(candidate.Qualities, candidate.HasDub, candidate.HasSub, candidate.AudioLanguages);

        if (currentIsStrm)
        {
            var curQ = currentQualities.Select(RankSingleQuality).DefaultIfEmpty(80).Max();
            var candQ = candidate.Qualities.Select(RankSingleQuality).DefaultIfEmpty(0).Max();
            var materialQuality = candQ >= 100 && candQ > curQ;
            var curLangTier = AnimeQualityComparer.ComputeAnimeLanguageTier(
                currentHasDub ? ["en", "ja"] : ["ja"],
                hasSubtitles: true);
            var candLangTier = AnimeQualityComparer.ComputeAnimeLanguageTier(
                candidate.AudioLanguages.Count > 0 ? candidate.AudioLanguages : (candidate.HasDub ? ["en", "ja"] : ["ja"]),
                hasSubtitles: candidate.HasSub);
            return materialQuality || candLangTier > curLangTier;
        }

        return candidateRank > currentRank;
    }

    internal static void CheckEmbyProfiles(
        string query,
        string mediaType,
        ConcurrentBag<SourceAvailabilityMatch> matches,
        ConcurrentBag<string> warnings)
    {
        try
        {
            var normQ = ConsumetTitleResolver.NormalizeComparisonKey(query);
            if (string.IsNullOrEmpty(normQ))
            {
                return;
            }

            var subDir = string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movies" : "tv";
            foreach (var root in GetEmbyRoots())
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                foreach (var profileDir in Directory.EnumerateDirectories(root))
                {
                    var profileName = Path.GetFileName(profileDir);
                    var mediaDir = Path.Combine(profileDir, subDir);
                    if (!Directory.Exists(mediaDir))
                    {
                        continue;
                    }

                    foreach (var itemDir in Directory.EnumerateDirectories(mediaDir))
                    {
                        var folderName = Path.GetFileName(itemDir);
                        if (!ConsumetTitleResolver.NormalizeComparisonKey(folderName).Contains(normQ, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        matches.Add(new SourceAvailabilityMatch(
                            Source: $"emby:{profileName}",
                            Kind: "library",
                            Title: folderName,
                            MatchedId: folderName,
                            MediaType: mediaType,
                            Available: true,
                            Qualities: Array.Empty<string>(),
                            AudioLanguages: Array.Empty<string>(),
                            SubtitleLanguages: Array.Empty<string>(),
                            HasDub: false,
                            HasSub: true,
                            EpisodeCount: null,
                            Score: 92,
                            Notes: $"Synced Emby profile '{profileName}'"));
                        break;
                    }
                }

                break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"emby: {ex.Message}");
        }
    }

    private static int RankSingleQuality(string? q) => q?.Trim().ToLowerInvariant() switch
    {
        "remux" => 110,
        "2160p" or "4k" => 100,
        "1080p" => 80,
        "bluray" => 75,
        "web-dl" or "webdl" => 65,
        "720p" => 55,
        "webrip" => 50,
        "480p" => 30,
        "360p" => 15,
        _ => 0,
    };
}
