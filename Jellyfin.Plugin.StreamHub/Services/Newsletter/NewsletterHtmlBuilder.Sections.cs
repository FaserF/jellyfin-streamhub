using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using Jellyfin.Plugin.StreamHub.Models;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

internal static partial class NewsletterHtmlBuilder
{
    internal static IReadOnlyList<NewsletterEntry> GroupMovieFranchises(IReadOnlyList<NewsletterEntry> movies, bool isDe = true)
    {
        if (movies.Count <= 12)
        {
            return movies;
        }

        var groups = new Dictionary<string, List<NewsletterEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in movies)
        {
            var key = !string.IsNullOrWhiteSpace(m.CollectionName)
                ? m.CollectionName.Trim()
                : SequelSuffixRegex.Replace(m.Title, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                key = m.Title;
            }

            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<NewsletterEntry>();
                groups[key] = list;
            }

            list.Add(m);
        }

        var result = new List<NewsletterEntry>();
        foreach (var (key, list) in groups)
        {
            if (list.Count == 1)
            {
                result.Add(list[0]);
                continue;
            }

            var ordered = list.OrderBy(x => x.ProductionYear ?? int.MaxValue).ThenBy(x => x.Title).ToList();
            var years = ordered.Where(x => x.ProductionYear is > 1900).Select(x => x.ProductionYear!.Value).ToList();
            var yearRange = years.Count > 0
                ? (years.Min() == years.Max() ? years.Min().ToString(CultureInfo.InvariantCulture) : $"{years.Min()}–{years.Max()}")
                : null;
            var best = ordered.OrderByDescending(x => x.Rating ?? 0).ThenByDescending(x => x.ProductionYear ?? 0).First();
            var combinedSource = string.Join("/", ordered.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase));
            var moreSuffix = ordered.Count > 4
                ? (isDe ? $" (+{ordered.Count - 4} weitere)" : $" (+{ordered.Count - 4} more)")
                : string.Empty;
            var summaryTitles = string.Join(", ", ordered.Take(4).Select(x => x.Title)) + moreSuffix;
            var title = isDe
                ? $"{key}-Reihe ({ordered.Count} Filme)"
                : $"{key} Collection ({ordered.Count} Movies)";
            var overview = isDe
                ? $"Zusammenfassung ({yearRange ?? "div. Jahre"}): {summaryTitles}"
                : $"Summary ({yearRange ?? "various years"}): {summaryTitles}";

            result.Add(new NewsletterEntry(
                best.Id,
                title,
                combinedSource,
                years.Count > 0 ? years.Max() : best.ProductionYear,
                ordered.Max(x => x.Rating),
                ordered.Max(x => x.AddedUtc),
                overview,
                best.PosterUrl,
                best.MediaUrl,
                key,
                yearRange,
                best.ExternalInfoUrl,
                best.Genres,
                ordered.Max(x => x.AiMatchPercent),
                0,
                null,
                ordered.All(x => x.IsAnime)));
        }

        return result;
    }

    internal static IReadOnlyList<NewsletterEntry> OrderHighlights(
        IReadOnlyList<NewsletterEntry> items,
        int maxItems,
        string sortMode = "rating_newest",
        bool sortByAiMatch = false)
    {
        if (sortByAiMatch && items.Any(x => x.AiMatchPercent.HasValue))
        {
            return items
                .OrderByDescending(x => x.AiMatchPercent ?? -1)
                .ThenByDescending(x => x.Rating ?? 0)
                .ThenByDescending(x => x.AddedUtc)
                .ToList();
        }

        IEnumerable<NewsletterEntry> ordered = sortMode.ToLowerInvariant() switch
        {
            "newest" => items.OrderByDescending(x => x.AddedUtc).ThenByDescending(x => x.ProductionYear ?? 0),
            "rating" => items.OrderByDescending(x => x.Rating ?? 0).ThenByDescending(x => x.AddedUtc),
            "title" => items.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase),
            _ => items.Count <= maxItems
                ? items.OrderByDescending(x => x.AddedUtc).ThenByDescending(x => x.Rating ?? 0)
                : items.OrderByDescending(x => x.Rating ?? 0).ThenByDescending(x => x.ProductionYear ?? 0).ThenByDescending(x => x.AddedUtc)
        };
        return ordered.ToList();
    }

    internal static IReadOnlyList<NewsletterEntry> SelectHighlights(
        IReadOnlyList<NewsletterEntry> items,
        int maxItems,
        string sortMode = "rating_newest",
        bool sortByAiMatch = false) =>
        OrderHighlights(items, maxItems, sortMode, sortByAiMatch).Take(maxItems).ToList();

    internal static string FormatEpisodeBadge(int newEpisodeCount, string? episodeRange, bool isDe)
    {
        if (newEpisodeCount <= 0)
        {
            return string.Empty;
        }

        var unit = isDe
            ? (newEpisodeCount == 1 ? "neue Folge" : "neue Folgen")
            : (newEpisodeCount == 1 ? "new episode" : "new episodes");
        return !string.IsNullOrWhiteSpace(episodeRange)
            ? $"{episodeRange} · {newEpisodeCount} {unit}"
            : $"+{newEpisodeCount} {unit}";
    }

    private static string FormatSourceBreakdown(IReadOnlyList<NewsletterEntry> items)
    {
        if (items.Count == 0)
        {
            return string.Empty;
        }

        var counts = items
            .GroupBy(i => string.IsNullOrWhiteSpace(i.Source) ? "Local" : i.Source, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{WebUtility.HtmlEncode(g.Key)}: {g.Count()}");
        return string.Join(" · ", counts);
    }

    private static string ResolveSourceBadgeColor(string? source)
    {
        var s = (source ?? string.Empty).Trim();
        if (s.Contains("Emby", StringComparison.OrdinalIgnoreCase)) return "#059669";
        if (s.Contains("Blessed", StringComparison.OrdinalIgnoreCase)) return "#7c3aed";
        if (s.Contains("Void", StringComparison.OrdinalIgnoreCase)) return "#4f46e5";
        if (s.Contains("Silo", StringComparison.OrdinalIgnoreCase)) return "#d97706";
        if (s.Contains("Dexter", StringComparison.OrdinalIgnoreCase)) return "#e11d48";
        if (s.Contains("AnimeKai", StringComparison.OrdinalIgnoreCase)) return "#db2777";
        return "#00a4dc";
    }

    private static void AppendSection(
        StringBuilder sb,
        string heading,
        IReadOnlyList<NewsletterEntry> items,
        int remainingCount,
        bool showSourceBadge,
        bool isDe)
    {
        sb.Append($"""
<tr><td style="padding:20px 24px 8px;">
  <h2 class="jf-heading" style="margin:0 0 12px;font-size:18px;color:#0f172a;border-bottom:1px solid #e2e8f0;padding-bottom:8px;">{WebUtility.HtmlEncode(heading)}</h2>
""");
        var ratingCulture = isDe ? GermanCulture : CultureInfo.InvariantCulture;
        foreach (var item in items)
        {
            var yearLabel = item.SubtitleDetail ?? (item.ProductionYear is > 1900 ? item.ProductionYear.Value.ToString(CultureInfo.InvariantCulture) : (isDe ? "k. A." : "N/A"));
            var addedStr = isDe
                ? item.AddedUtc.ToLocalTime().ToString("dd.MM.yyyy", GermanCulture)
                : item.AddedUtc.ToLocalTime().ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);
            var badgeBg = ResolveSourceBadgeColor(item.Source);
            var extUrl = !string.IsNullOrWhiteSpace(item.ExternalInfoUrl) ? WebUtility.HtmlEncode(item.ExternalInfoUrl) : null;
            var yearBadgeInner = $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:#334155;color:#e2e8f0;padding:2px 7px;border-radius:4px;font-size:11px;\">{WebUtility.HtmlEncode(yearLabel)}</span>";
            var yearHtml = extUrl != null
                ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{yearBadgeInner}</a>"
                : yearBadgeInner;
            var ratingHtml = string.Empty;
            if (item.Rating is > 0)
            {
                var ratingBadgeInner = $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:#334155;color:#fbbf24;padding:2px 6px;border-radius:4px;font-size:11px;\">★ {item.Rating.Value.ToString("0.0", ratingCulture)}</span>";
                ratingHtml = extUrl != null
                    ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{ratingBadgeInner}</a>"
                    : ratingBadgeInner;
            }

            var episodeBadgeText = FormatEpisodeBadge(item.NewEpisodeCount, item.EpisodeRange, isDe);
            var episodeHtml = !string.IsNullOrWhiteSpace(episodeBadgeText)
                ? $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:#0284c7;color:#ffffff;padding:2px 7px;border-radius:4px;font-size:11px;font-weight:bold;\">{WebUtility.HtmlEncode(episodeBadgeText)}</span>"
                : string.Empty;

            var aiMatchHtml = string.Empty;
            if (item.AiMatchPercent.HasValue)
            {
                var pct = Math.Clamp(item.AiMatchPercent.Value, 0, 100);
                var matchBg = pct >= 85 ? "#059669" : pct >= 65 ? "#0284c7" : pct >= 45 ? "#d97706" : "#475569";
                aiMatchHtml = $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:{matchBg};color:#ffffff;padding:2px 6px;border-radius:4px;font-size:11px;font-weight:bold;\">🎯 {pct}% Match</span>";
            }

            var overview = string.IsNullOrWhiteSpace(item.Overview)
                ? (isDe ? "Keine Beschreibung verfügbar." : "No description available.")
                : (item.Overview.Length > 140 ? item.Overview[..137] + "..." : item.Overview);
            var link = !string.IsNullOrWhiteSpace(item.MediaUrl) ? WebUtility.HtmlEncode(item.MediaUrl) : "#";
            var posterCell = !string.IsNullOrWhiteSpace(item.PosterUrl)
                ? $"<td width=\"76\" valign=\"top\" style=\"padding:12px 0 12px 12px;\"><a href=\"{link}\"><img src=\"{WebUtility.HtmlEncode(item.PosterUrl)}\" alt=\"{WebUtility.HtmlEncode(item.Title)}\" width=\"64\" height=\"96\" style=\"display:block;border-radius:6px;object-fit:cover;background:#1e293b;\" /></a></td>"
                : string.Empty;

            sb.Append($"""
  <table role="presentation" class="jf-item" width="100%" cellspacing="0" cellpadding="0" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;margin-bottom:12px;">
    <tr>
      {posterCell}
      <td valign="top" style="padding:12px 14px;">
        <div style="margin-bottom:6px;line-height:1.8;">
          {(showSourceBadge ? $"<span style=\"background:{badgeBg};color:#ffffff;padding:2px 7px;border-radius:4px;font-size:11px;font-weight:bold;margin-right:6px;\">{WebUtility.HtmlEncode(item.Source)}</span>" : string.Empty)}{yearHtml}{ratingHtml}{episodeHtml}{aiMatchHtml}
        </div>
        <div style="font-size:16px;font-weight:bold;margin-bottom:4px;">
          <a href="{link}" class="jf-title" style="color:#0f172a;text-decoration:none;">{WebUtility.HtmlEncode(item.Title)}</a>
        </div>
        <div class="jf-muted" style="font-size:12px;color:#64748b;margin-bottom:6px;">{(isDe ? "Hinzugefügt am" : "Added on")} {WebUtility.HtmlEncode(addedStr)}</div>
        <div class="jf-text" style="font-size:13px;color:#334155;line-height:1.45;">{WebUtility.HtmlEncode(overview)}</div>
      </td>
    </tr>
  </table>
""");
        }

        if (remainingCount > 0)
        {
            var moreText = isDe
                ? $"… sowie {remainingCount} weitere Neuheiten unten aufgeführt."
                : $"… plus {remainingCount} more additions listed below.";
            sb.Append($"<p class=\"jf-muted\" style=\"margin:4px 0 12px;font-size:12px;color:#64748b;text-align:center;\">{moreText}</p>");
        }

        sb.Append("</td></tr>");
    }

    private static void AppendMoreAdditionsSection(
        StringBuilder sb,
        IReadOnlyList<NewsletterEntry> overflowMovies,
        IReadOnlyList<NewsletterEntry> overflowSeries,
        bool isDe)
    {
        var heading = isDe ? "Weitere Neuzugänge" : "More Additions";
        sb.Append($"""
<tr><td style="padding:16px 24px 8px;">
  <h2 class="jf-heading" style="margin:0 0 10px;font-size:16px;color:#0f172a;border-bottom:1px solid #e2e8f0;padding-bottom:6px;">{heading}</h2>
  <div class="jf-item" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:10px 14px;">
    <ul style="margin:0;padding-left:18px;font-size:13px;line-height:1.65;">
""");
        var allOverflow = overflowMovies.Select(m => (Entry: m, Kind: isDe ? "Film" : "Movie"))
            .Concat(overflowSeries.Select(s => (Entry: s, Kind: isDe ? "Serie" : "Series")))
            .Take(40);
        foreach (var (entry, kind) in allOverflow)
        {
            var yearSuffix = entry.ProductionYear is > 1900 ? $" ({entry.ProductionYear.Value})" : string.Empty;
            var epBadge = FormatEpisodeBadge(entry.NewEpisodeCount, entry.EpisodeRange, isDe);
            var epSuffix = !string.IsNullOrWhiteSpace(epBadge) ? $" · {epBadge}" : string.Empty;
            var label = $"{WebUtility.HtmlEncode(entry.Title)}{WebUtility.HtmlEncode(yearSuffix)}";
            var titleHtml = !string.IsNullOrWhiteSpace(entry.MediaUrl)
                ? $"<a href=\"{WebUtility.HtmlEncode(entry.MediaUrl)}\" class=\"jf-title\" style=\"color:#0f172a;text-decoration:none;font-weight:600;\">{label}</a>"
                : $"<span class=\"jf-title\" style=\"color:#0f172a;font-weight:600;\">{label}</span>";
            sb.Append($"<li class=\"jf-text\" style=\"color:#334155;\">{titleHtml} <span class=\"jf-muted\" style=\"color:#64748b;font-size:12px;\">[{WebUtility.HtmlEncode(kind)}{WebUtility.HtmlEncode(epSuffix)}]</span></li>");
        }

        sb.Append("</ul></div></td></tr>");
    }

    private static void AppendPersonalizedDigestSections(
        StringBuilder sb,
        WeeklyDigestResponse digest,
        Configuration.PluginConfiguration? config,
        string? jellyfinUrl,
        bool isDe)
    {
        var jfBase = !string.IsNullOrWhiteSpace(jellyfinUrl) ? jellyfinUrl.TrimEnd('/') : null;

        if (digest.NewInJellyfinForYou.Count > 0)
        {
            var localHeading = isDe
                ? "Neu in Jellyfin — Für dich kuratiert"
                : "New in Jellyfin — Curated for You";
            var localCards = digest.NewInJellyfinForYou.Take(8).Select(i => new NewsletterRecommendation(
                i.Title,
                string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "Movie" : "Series",
                i.Year,
                i.Rating,
                i.PosterUrl,
                jfBase != null && i.ItemId.HasValue ? $"{jfBase}/web/#/details?id={i.ItemId.Value:N}" : null,
                null,
                !string.IsNullOrWhiteSpace(i.Reason)
                    ? i.Reason
                    : LibraryBadgeResolver.ResolveBadge(i.LibraryName, config?.NewsletterLibraryBadgeMappings))).ToList();
            AppendRecommendationsSection(sb, localCards, isDe, localHeading, "#059669");
        }

        if (digest.NewEpisodesForYou.Count > 0)
        {
            var catchUpHeading = isDe
                ? "Neue Folgen deiner Serien & Animes"
                : "New Episodes for Your Series & Anime";
            var catchUpCards = digest.NewEpisodesForYou.Take(6).Select(c => new NewsletterRecommendation(
                string.IsNullOrWhiteSpace(c.NextEpisodeLabel) ? c.SeriesTitle : $"{c.SeriesTitle} · {c.NextEpisodeLabel}",
                c.IsAnime ? "Anime" : "Series",
                c.Year,
                c.Rating,
                c.PosterUrl,
                c.MediaUrl,
                null,
                !string.IsNullOrWhiteSpace(c.NextEpisodeTitle) ? c.NextEpisodeTitle : c.Reason)).ToList();
            AppendRecommendationsSection(sb, catchUpCards, isDe, catchUpHeading, "#0284c7");
        }

        if (digest.WeekendGemsAndSeerr.Count > 0)
        {
            var seerrHeading = isDe
                ? "Hidden Gems & Seerr-Tipps fürs Wochenende"
                : "Hidden Gems & Seerr Picks for the Weekend";
            var seerrBase = !string.IsNullOrWhiteSpace(config?.NewsletterSeerrUrl)
                ? config!.NewsletterSeerrUrl.TrimEnd('/')
                : config?.SeerrUrl?.TrimEnd('/');
            var seerrCards = digest.WeekendGemsAndSeerr.Take(6).Select(i => new NewsletterRecommendation(
                i.Title,
                string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "Movie" : "Series",
                i.Year,
                i.Rating,
                i.PosterUrl,
                !string.IsNullOrWhiteSpace(seerrBase) && i.TmdbId is > 0
                    ? $"{seerrBase}/{(string.Equals(i.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tv")}/{i.TmdbId.Value}"
                    : null,
                null,
                i.Reason)).ToList();
            AppendRecommendationsSection(sb, seerrCards, isDe, seerrHeading, "#7c3aed");
        }
    }

    private static void AppendRecommendationsSection(
        StringBuilder sb,
        IReadOnlyList<NewsletterRecommendation> recommendations,
        bool isDe,
        string? customHeading = null,
        string badgeColor = "#7c3aed")
    {
        var heading = customHeading ?? (isDe
            ? "Empfehlungen für dich — Was du als Nächstes schauen solltest"
            : "Recommended for you — What to watch next");
        var ratingCulture = isDe ? GermanCulture : CultureInfo.InvariantCulture;
        sb.Append($"""
<tr><td style="padding:20px 24px 8px;">
  <h2 class="jf-heading" style="margin:0 0 12px;font-size:18px;color:#0f172a;border-bottom:1px solid #e2e8f0;padding-bottom:8px;">{WebUtility.HtmlEncode(heading)}</h2>
""");
        foreach (var rec in recommendations)
        {
            var link = !string.IsNullOrWhiteSpace(rec.MediaUrl) ? WebUtility.HtmlEncode(rec.MediaUrl) : "#";
            var extUrl = !string.IsNullOrWhiteSpace(rec.ExternalInfoUrl) ? WebUtility.HtmlEncode(rec.ExternalInfoUrl) : null;
            var yearLabel = rec.Year is > 1900 ? rec.Year.Value.ToString(CultureInfo.InvariantCulture) : (isDe ? "k. A." : "N/A");
            var yearBadgeInner = $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:#334155;color:#e2e8f0;padding:2px 7px;border-radius:4px;font-size:11px;\">{WebUtility.HtmlEncode(yearLabel)}</span>";
            var yearHtml = extUrl != null
                ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{yearBadgeInner}</a>"
                : yearBadgeInner;
            var ratingHtml = string.Empty;
            if (rec.Rating is > 0)
            {
                var ratingInner = $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:#334155;color:#fbbf24;padding:2px 6px;border-radius:4px;font-size:11px;\">★ {rec.Rating.Value.ToString("0.0", ratingCulture)}</span>";
                ratingHtml = extUrl != null
                    ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{ratingInner}</a>"
                    : ratingInner;
            }

            var typeLabel = string.Equals(rec.MediaType, "Anime", StringComparison.OrdinalIgnoreCase)
                ? "Anime"
                : (string.Equals(rec.MediaType, "Series", StringComparison.OrdinalIgnoreCase)
                    ? (isDe ? "Serie" : "Series")
                    : (isDe ? "Film" : "Movie"));
            var typeBadge = $"<span style=\"display:inline-block;white-space:nowrap;margin:0 4px 4px 0;background:{badgeColor};color:#ffffff;padding:2px 7px;border-radius:4px;font-size:11px;font-weight:bold;\">{typeLabel}</span>";
            var posterCell = !string.IsNullOrWhiteSpace(rec.PosterUrl)
                ? $"<td width=\"76\" valign=\"top\" style=\"padding:12px 0 12px 12px;\"><a href=\"{link}\"><img src=\"{WebUtility.HtmlEncode(rec.PosterUrl)}\" alt=\"{WebUtility.HtmlEncode(rec.Title)}\" width=\"64\" height=\"96\" style=\"display:block;border-radius:6px;object-fit:cover;background:#1e293b;\" /></a></td>"
                : string.Empty;

            sb.Append($"""
  <table role="presentation" class="jf-item" width="100%" cellspacing="0" cellpadding="0" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;margin-bottom:12px;">
    <tr>
      {posterCell}
      <td valign="top" style="padding:12px 14px;">
        <div style="margin-bottom:6px;">{typeBadge}{yearHtml}{ratingHtml}</div>
        <div style="font-size:16px;font-weight:bold;margin-bottom:6px;">
          <a href="{link}" class="jf-title" style="color:#0f172a;text-decoration:none;">{WebUtility.HtmlEncode(rec.Title)}</a>
        </div>
        <div class="jf-text" style="font-size:13px;color:#334155;line-height:1.45;">{WebUtility.HtmlEncode(rec.Reason)}</div>
      </td>
    </tr>
  </table>
""");
        }

        sb.Append("</td></tr>");
    }

    private static void AppendFooter(
        StringBuilder sb,
        string? jellyfinUrl,
        string ctaText,
        string resolvedFooter,
        Configuration.PluginConfiguration? config,
        string? selfServiceUrl,
        string? unsubscribeUrl,
        bool isDe)
    {
        var safeUrl = !string.IsNullOrWhiteSpace(jellyfinUrl) ? WebUtility.HtmlEncode(jellyfinUrl.TrimEnd('/')) : "#";
        var seerrRaw = !string.IsNullOrWhiteSpace(config?.NewsletterSeerrUrl)
            ? config!.NewsletterSeerrUrl.Trim()
            : (!string.IsNullOrWhiteSpace(config?.SeerrUrl) && config!.SeerrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? config.SeerrUrl.Trim()
                : string.Empty);
        var seerrPrompt = isDe ? "Fehlt dir ein Film oder eine Serie?" : "Missing a movie or series?";
        var seerrLinkLabel = isDe ? "Jetzt über Seerr beantragen →" : "Request it on Seerr →";
        var seerrHtml = !string.IsNullOrWhiteSpace(seerrRaw)
            ? $"<p class=\"jf-text\" style=\"margin:16px 0 0;font-size:13px;color:#334155;\">{seerrPrompt} <a href=\"{WebUtility.HtmlEncode(seerrRaw.TrimEnd('/'))}\" class=\"jf-link\" style=\"color:#0284c7;font-weight:bold;text-decoration:none;\">{seerrLinkLabel}</a></p>"
            : string.Empty;

        var actionLinks = new List<string>();
        var effectiveSelfServiceUrl = !string.IsNullOrWhiteSpace(selfServiceUrl)
            ? selfServiceUrl
            : (!string.IsNullOrWhiteSpace(jellyfinUrl) ? $"{jellyfinUrl.TrimEnd('/')}/StreamHub/Newsletter/SelfService" : "/StreamHub/Newsletter/SelfService");
        var prefsLabel = isDe ? "Newsletter-Einstellungen anpassen" : "Customize newsletter preferences";
        actionLinks.Add($"<a href=\"{WebUtility.HtmlEncode(effectiveSelfServiceUrl)}\" class=\"jf-link\" style=\"color:#0284c7;text-decoration:none;\">{prefsLabel}</a>");

        if (!string.IsNullOrWhiteSpace(unsubscribeUrl))
        {
            var unsubLabel = isDe ? "Newsletter abbestellen" : "Unsubscribe";
            actionLinks.Add($"<a href=\"{WebUtility.HtmlEncode(unsubscribeUrl)}\" class=\"jf-muted\" style=\"color:#64748b;text-decoration:underline;\">{unsubLabel}</a>");
        }

        var actionsHtml = actionLinks.Count > 0
            ? $"<p class=\"jf-muted\" style=\"margin:14px 0 0;font-size:12px;color:#64748b;\">{string.Join(" &nbsp;·&nbsp; ", actionLinks)}</p>"
            : string.Empty;
        var footerLine = !string.IsNullOrWhiteSpace(resolvedFooter)
            ? $"<p class=\"jf-muted\" style=\"margin:10px 0 0;font-size:11px;color:#64748b;\">{WebUtility.HtmlEncode(resolvedFooter)}</p>"
            : string.Empty;

        sb.Append($"""
<tr><td class="jf-item" style="padding:22px 24px;text-align:center;border-top:1px solid #e2e8f0;background-color:#f8fafc;">
  <a href="{safeUrl}" style="display:inline-block;padding:12px 26px;background:linear-gradient(135deg,#aa5cc3,#00a4dc);color:#ffffff;text-decoration:none;border-radius:8px;font-weight:bold;font-size:14px;">{WebUtility.HtmlEncode(ctaText)}</a>
  {seerrHtml}
  {actionsHtml}
  {footerLine}
</td></tr>
</table>
</td></tr>
</table>
</body>
</html>
""");
    }
}
