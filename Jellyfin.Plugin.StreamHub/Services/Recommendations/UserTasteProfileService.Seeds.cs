using System;
using System.Collections.Generic;
using System.Linq;
using FaserF.Jellyfin.Common.Recommendations;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class UserTasteProfileService
{
    private const int MaxDiverseSeeds = 24;
    private const int RecentSeedWindowDays = 180;

    private static List<TasteSeedEntry> BuildDiverseSeeds(
        IReadOnlyList<EngagedEntry> hits,
        IReadOnlyDictionary<string, double> genreWeights)
    {
        var pool = hits
            .Where(h => h.TmdbId.HasValue && h.TmdbId.Value > 0 && !h.IsEmptyShell)
            .OrderByDescending(h => h.Score)
            .DistinctBy(h => (h.TmdbId!.Value, h.MediaType))
            .ToList();

        if (pool.Count == 0)
        {
            return new List<TasteSeedEntry>();
        }

        var cutoffUtc = DateTime.UtcNow.AddDays(-RecentSeedWindowDays);
        var chosen = new List<TasteSeedEntry>(MaxDiverseSeeds);
        var usedTmdb = new HashSet<(int, string)>();
        var usedFranchises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var coveredGenres = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        bool TryAdd(EngagedEntry e, string slot)
        {
            if (chosen.Count >= MaxDiverseSeeds)
            {
                return false;
            }

            var tmdbKey = (e.TmdbId!.Value, e.MediaType);
            if (usedTmdb.Contains(tmdbKey))
            {
                return false;
            }

            var franchiseKey = FranchiseMatcher.CanonicalizeFranchiseKey(e.RawTitle);
            if (franchiseKey.Length >= 4 && usedFranchises.Contains(franchiseKey))
            {
                return false;
            }

            usedTmdb.Add(tmdbKey);
            if (franchiseKey.Length >= 4)
            {
                usedFranchises.Add(franchiseKey);
            }

            foreach (var g in TasteProfileHelpers.ExpandCanonicalGenres(e.Genres).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!TasteProfileHelpers.DefaultNoiseGenres.Contains(g) &&
                    !string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase))
                {
                    coveredGenres[g] = coveredGenres.GetValueOrDefault(g) + 1;
                }
            }

            chosen.Add(new TasteSeedEntry(
                e.TmdbId.Value,
                e.MediaType,
                e.RawTitle,
                e.IsAnime,
                e.Score,
                e.LastPlayed,
                e.Genres.ToList(),
                slot));
            return true;
        }

        void FillBucket(Func<EngagedEntry, bool> pred, int bucketMax)
        {
            var bucket = pool.Where(pred).ToList();
            if (bucket.Count == 0)
            {
                return;
            }

            var byScore = bucket.OrderByDescending(e => e.Score).ToList();
            var byRecent = bucket
                .Where(e => e.LastPlayed.HasValue && e.LastPlayed.Value >= cutoffUtc)
                .OrderByDescending(e => e.LastPlayed!.Value)
                .ThenByDescending(e => e.Score)
                .ToList();

            var taken = 0;
            var scoreIdx = 0;
            var recentIdx = 0;

            while (taken < bucketMax && chosen.Count < MaxDiverseSeeds)
            {
                var addedAny = false;

                // 1. Top-scored unseen franchise
                while (scoreIdx < byScore.Count)
                {
                    if (TryAdd(byScore[scoreIdx++], "top"))
                    {
                        taken++;
                        addedAny = true;
                        break;
                    }
                }

                if (taken >= bucketMax || chosen.Count >= MaxDiverseSeeds)
                {
                    break;
                }

                // 2. Most recently watched unseen franchise (within 180d)
                while (recentIdx < byRecent.Count)
                {
                    if (TryAdd(byRecent[recentIdx++], "recent"))
                    {
                        taken++;
                        addedAny = true;
                        break;
                    }
                }

                if (taken >= bucketMax || chosen.Count >= MaxDiverseSeeds)
                {
                    break;
                }

                // 3. Genre-spread unseen franchise covering an under-represented user genre
                var genreCandidate = byScore
                    .Where(e => !usedTmdb.Contains((e.TmdbId!.Value, e.MediaType)))
                    .Select(e =>
                    {
                        var normGenres = TasteProfileHelpers.ExpandCanonicalGenres(e.Genres)
                            .Where(g => !TasteProfileHelpers.DefaultNoiseGenres.Contains(g) &&
                                        !string.Equals(g, "Animation", StringComparison.OrdinalIgnoreCase))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        var novelty = normGenres.Sum(g =>
                        {
                            var affinity = genreWeights.GetValueOrDefault(g, 1.0);
                            var count = coveredGenres.GetValueOrDefault(g, 0);
                            return affinity / (1.0 + count);
                        });
                        return (Entry: e, Rank: novelty * 10.0 + (e.Score * 0.25));
                    })
                    .OrderByDescending(x => x.Rank)
                    .Select(x => x.Entry)
                    .FirstOrDefault();

                if (genreCandidate != null && TryAdd(genreCandidate, "genre"))
                {
                    taken++;
                    addedAny = true;
                }

                if (!addedAny)
                {
                    break;
                }
            }
        }

        // Balanced scope-aware buckets: enough anime TV seeds so single shows never dominate.
        FillBucket(e => e.MediaType == "tv" && e.IsAnime, 10);
        FillBucket(e => e.MediaType == "tv" && !e.IsAnime, 8);
        FillBucket(e => e.MediaType == "movie" && e.IsAnime, 4);
        FillBucket(e => e.MediaType == "movie" && !e.IsAnime, 4);

        // Backfill remaining slots from whole history if any bucket was small.
        foreach (var e in pool)
        {
            if (chosen.Count >= MaxDiverseSeeds)
            {
                break;
            }

            TryAdd(e, "top");
        }

        return chosen;
    }
}
