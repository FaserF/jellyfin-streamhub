using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Recommendations;

public partial class AiRecommendationService
{
    /// <summary>
    /// Builds the intelligent system and user prompts for OmniRoute.
    /// </summary>
    public static (string SystemPrompt, string UserPrompt) BuildPrompts(
        UserTasteProfile profile,
        IReadOnlyList<DismissedTitleEntry> dismissed,
        IReadOnlyList<string> trendingTitles,
        int count,
        string mediaType,
        int minEpisodes,
        string audioPref,
        string? moodPrompt,
        int minYear = 0,
        int? movieQuota = null,
        int? seriesQuota = null,
        IReadOnlyList<string>? rejectedFeedback = null)
    {
        var systemPrompt =
            "You are an expert film, TV series, and anime curator. Analyze the user's Jellyfin watch history, genre weights, recency, and anime/live-action balance, " +
            "and return ONLY a valid JSON array of objects (no prose, no markdown fences, no <think> tags). " +
            "Each object MUST have: title (string), year (int), mediaType (\"series\" or \"movie\"), episodeCount (int or null for movies), audioInfo (string), reason (string, concise 1-2 sentences citing specific watched hits), genres (string array). " +
            "NEVER recommend any title from the owned, in-progress, or dismissed exclusion lists (including spin-offs, sequels, fan-edits like 'Kai', or alternate titles of excluded franchises). " +
            "NEVER recommend news, talk shows, reality TV, soap operas, kids shows, or unrequested documentaries. Prioritize strong storytelling from episode 1 and high production value.";

        var sb = new StringBuilder();
        sb.AppendLine($"Return exactly {count} recommendations for user '{profile.Username}'.");
        sb.AppendLine($"Media type filter: {mediaType}.");
        if (movieQuota.HasValue || seriesQuota.HasValue)
        {
            sb.AppendLine($"STRICT QUOTA: Return {movieQuota ?? 0} movies (mediaType=\"movie\") and {seriesQuota ?? 0} series (mediaType=\"series\").");
        }
        else if (string.Equals(mediaType, "mix_all", StringComparison.OrdinalIgnoreCase))
        {
            var animePct = (int)Math.Round(profile.AnimeAffinityRatio * 100);
            sb.AppendLine($"IMPORTANT: Match the user's taste balance (observed ~{animePct}% anime / ~{100 - animePct}% live-action) with a gripping mix of Movies, Series, and Anime.");
        }

        if (mediaType != "anime_movies" && mediaType != "movies")
        {
            sb.AppendLine($"Minimum episodes for series: {minEpisodes}+ episodes (unless it is a prestige miniseries or high-craft completed series).");
        }

        if (minYear > 0)
        {
            sb.AppendLine($"Minimum release year: {minYear} or newer (do NOT recommend anything released before {minYear}).");
        }

        sb.AppendLine($"Audio/Dub preference: {audioPref} (ensure recommended titles actually have this audio track available).");
        if (!string.IsNullOrWhiteSpace(moodPrompt))
        {
            sb.AppendLine($"Additional user mood/request: {moodPrompt.Trim()}");
        }

        if (profile.GenreWeights.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Top weighted genres from watch history:");
            sb.AppendLine(string.Join(", ", profile.GenreWeights.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{kv.Key} ({kv.Value:0.#})")));
        }

        if (profile.RecentActivity.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Recently watched (high recency weight):");
            sb.AppendLine(string.Join(", ", profile.RecentActivity.Take(12)));
        }

        sb.AppendLine();
        sb.AppendLine("Completed / Rewatched / Deeply watched hits:");
        sb.AppendLine(profile.CompletedHits.Count > 0 ? string.Join(", ", profile.CompletedHits.Take(60)) : "(none)");

        if (profile.InProgressTitles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Currently watching / In progress (DO NOT recommend these or their direct sequels):");
            sb.AppendLine(string.Join(", ", profile.InProgressTitles.Take(25)));
        }

        if (profile.DroppedEarly.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Started & dropped early (avoid similar pacing/flaws):");
            sb.AppendLine(string.Join(", ", profile.DroppedEarly));
        }

        if (trendingTitles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Taste-aligned Trending / Similar candidates (prefer strong matches from this pool if they fit, otherwise pick better classics):");
            sb.AppendLine(string.Join(", ", trendingTitles.Take(25)));
        }

        if (rejectedFeedback != null && rejectedFeedback.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("PREVIOUSLY REJECTED CANDIDATES (DO NOT repeat these; provide fresh unowned replacements):");
            sb.AppendLine(string.Join(", ", rejectedFeedback.Distinct(StringComparer.OrdinalIgnoreCase).Take(40)));
        }

        if (dismissed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("EXCLUSION LIST - Already seen / dismissed by user (NEVER recommend):");
            sb.AppendLine(string.Join(", ", dismissed.Select(d => $"{d.Title} ({d.Reason})")));
        }

        var ownedForPrompt = profile.PriorityOwnedExclusions.Count > 0 ? profile.PriorityOwnedExclusions : profile.AllOwnedTitles;
        if (ownedForPrompt.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("EXCLUSION LIST - Already owned in Jellyfin (NEVER recommend):");
            sb.AppendLine(string.Join(", ", ownedForPrompt.Take(160)));
        }

        return (systemPrompt, sb.ToString());
    }
}
