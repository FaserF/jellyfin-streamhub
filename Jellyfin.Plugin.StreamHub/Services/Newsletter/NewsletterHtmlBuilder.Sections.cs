using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

internal static partial class NewsletterHtmlBuilder
{
    internal static IReadOnlyList<NewsletterEntry> GroupMovieFranchises(IReadOnlyList<NewsletterEntry> movies)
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
            var sources = ordered.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase);
            var combinedSource = string.Join("/", sources);
            var summaryTitles = string.Join(", ", ordered.Take(4).Select(x => x.Title)) + (ordered.Count > 4 ? $" (+{ordered.Count - 4} weitere)" : string.Empty);
            result.Add(new NewsletterEntry(
                best.Id,
                $"{key}-Reihe ({ordered.Count} Filme)",
                combinedSource,
                years.Count > 0 ? years.Max() : best.ProductionYear,
                ordered.Max(x => x.Rating),
                ordered.Max(x => x.AddedUtc),
                $"Zusammenfassung ({yearRange ?? "div. Jahre"}): {summaryTitles}",
                best.PosterUrl,
                best.MediaUrl,
                key,
                yearRange,
                best.ExternalInfoUrl,
                best.Genres,
                ordered.Max(x => x.AiMatchPercent)));
        }

        return result;
    }

    internal static IReadOnlyList<NewsletterEntry> SelectHighlights(IReadOnlyList<NewsletterEntry> items, int maxItems, string sortMode = "rating_newest", bool sortByAiMatch = false)
    {
        if (sortByAiMatch && items.Any(x => x.AiMatchPercent.HasValue))
        {
            return items
                .OrderByDescending(x => x.AiMatchPercent ?? -1)
                .ThenByDescending(x => x.Rating ?? 0)
                .ThenByDescending(x => x.AddedUtc)
                .Take(maxItems)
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
        return ordered.Take(maxItems).ToList();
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

    private static void AppendSection(StringBuilder sb, string heading, IReadOnlyList<NewsletterEntry> items, int remainingCount, bool showSourceBadge, bool isDe)
    {
        sb.Append($"""
<tr><td style="padding:20px 24px 8px;">
  <h2 class="jf-heading" style="margin:0 0 12px;font-size:18px;color:#0f172a;border-bottom:1px solid #e2e8f0;padding-bottom:8px;">{WebUtility.HtmlEncode(heading)}</h2>
""");
        foreach (var item in items)
        {
            var yearLabel = item.SubtitleDetail ?? (item.ProductionYear is > 1900 ? item.ProductionYear.Value.ToString(CultureInfo.InvariantCulture) : "k. A.");
            var addedDe = item.AddedUtc.ToLocalTime().ToString("dd.MM.yyyy", GermanCulture);
            var badgeBg = ResolveSourceBadgeColor(item.Source);
            var extUrl = !string.IsNullOrWhiteSpace(item.ExternalInfoUrl) ? WebUtility.HtmlEncode(item.ExternalInfoUrl) : null;
            var yearBadgeInner = $"<span style=\"background:#334155;color:#e2e8f0;padding:2px 7px;border-radius:4px;font-size:11px;\">{WebUtility.HtmlEncode(yearLabel)}</span>";
            var yearHtml = extUrl != null
                ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{yearBadgeInner}</a>"
                : yearBadgeInner;
            var ratingHtml = string.Empty;
            if (item.Rating is > 0)
            {
                var ratingBadgeInner = $"<span style=\"background:#334155;color:#fbbf24;padding:2px 6px;border-radius:4px;font-size:11px;margin-left:6px;\">★ {item.Rating.Value.ToString("0.0", GermanCulture)}</span>";
                ratingHtml = extUrl != null
                    ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{ratingBadgeInner}</a>"
                    : ratingBadgeInner;
            }
            var aiMatchHtml = string.Empty;
            if (item.AiMatchPercent.HasValue)
            {
                var pct = Math.Clamp(item.AiMatchPercent.Value, 0, 100);
                var matchBg = pct >= 85 ? "#059669" : pct >= 65 ? "#0284c7" : pct >= 45 ? "#d97706" : "#475569";
                var matchText = isDe ? $"{pct}% Match" : $"{pct}% Match";
                aiMatchHtml = $"<span style=\"background:{matchBg};color:#ffffff;padding:2px 6px;border-radius:4px;font-size:11px;font-weight:bold;margin-left:6px;\">🎯 {matchText}</span>";
            }
            var overview = string.IsNullOrWhiteSpace(item.Overview)
                ? (isDe ? "Keine Beschreibung verfügbar." : "No description available.")
                : (item.Overview.Length > 200 ? item.Overview[..197] + "..." : item.Overview);
            var link = !string.IsNullOrWhiteSpace(item.MediaUrl) ? WebUtility.HtmlEncode(item.MediaUrl) : "#";
            var posterCell = !string.IsNullOrWhiteSpace(item.PosterUrl)
                ? $"<td width=\"76\" valign=\"top\" style=\"padding:12px 0 12px 12px;\"><a href=\"{link}\"><img src=\"{WebUtility.HtmlEncode(item.PosterUrl)}\" alt=\"{WebUtility.HtmlEncode(item.Title)}\" width=\"64\" height=\"96\" style=\"display:block;border-radius:6px;object-fit:cover;background:#1e293b;\" /></a></td>"
                : string.Empty;

            sb.Append($"""
  <table role="presentation" class="jf-item" width="100%" cellspacing="0" cellpadding="0" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;margin-bottom:12px;">
    <tr>
      {posterCell}
      <td valign="top" style="padding:12px 14px;">
        <div style="margin-bottom:6px;">
          {(showSourceBadge ? $"<span style=\"background:{badgeBg};color:#ffffff;padding:2px 7px;border-radius:4px;font-size:11px;font-weight:bold;margin-right:6px;\">{WebUtility.HtmlEncode(item.Source)}</span>" : string.Empty)}{yearHtml}
          {ratingHtml}
          {aiMatchHtml}
        </div>
        <div style="font-size:16px;font-weight:bold;margin-bottom:4px;">
          <a href="{link}" class="jf-title" style="color:#0f172a;text-decoration:none;">{WebUtility.HtmlEncode(item.Title)}</a>
        </div>
        <div class="jf-muted" style="font-size:12px;color:#64748b;margin-bottom:6px;">{(isDe ? "Hinzugefügt am" : "Added on")} {WebUtility.HtmlEncode(addedDe)}</div>
        <div class="jf-text" style="font-size:13px;color:#334155;line-height:1.4;">{WebUtility.HtmlEncode(overview)}</div>
      </td>
    </tr>
  </table>
""");
        }

        if (remainingCount > 0)
        {
            var moreText = isDe
                ? $"… sowie {remainingCount} weitere Neuheiten."
                : $"… and {remainingCount} more additions.";
            sb.Append($"<p class=\"jf-muted\" style=\"margin:4px 0 12px;font-size:13px;color:#64748b;text-align:center;\">{moreText}</p>");
        }

        sb.Append("</td></tr>");
    }

    private static void AppendRecommendationsSection(StringBuilder sb, IReadOnlyList<NewsletterRecommendation> recommendations, bool isDe)
    {
        var heading = isDe
            ? "🎯 Empfehlungen für dich — Was du als Nächstes schauen solltest"
            : "🎯 Recommended for you — What to watch next";
        sb.Append($"""
<tr><td style="padding:20px 24px 8px;">
  <h2 class="jf-heading" style="margin:0 0 12px;font-size:18px;color:#0f172a;border-bottom:1px solid #e2e8f0;padding-bottom:8px;">{WebUtility.HtmlEncode(heading)}</h2>
""");
        foreach (var rec in recommendations)
        {
            var link = !string.IsNullOrWhiteSpace(rec.MediaUrl) ? WebUtility.HtmlEncode(rec.MediaUrl) : "#";
            var extUrl = !string.IsNullOrWhiteSpace(rec.ExternalInfoUrl) ? WebUtility.HtmlEncode(rec.ExternalInfoUrl) : null;
            var yearLabel = rec.Year is > 1900 ? rec.Year.Value.ToString(CultureInfo.InvariantCulture) : "k. A.";
            var yearBadgeInner = $"<span style=\"background:#334155;color:#e2e8f0;padding:2px 7px;border-radius:4px;font-size:11px;\">{WebUtility.HtmlEncode(yearLabel)}</span>";
            var yearHtml = extUrl != null
                ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{yearBadgeInner}</a>"
                : yearBadgeInner;
            var ratingHtml = string.Empty;
            if (rec.Rating is > 0)
            {
                var ratingInner = $"<span style=\"background:#334155;color:#fbbf24;padding:2px 6px;border-radius:4px;font-size:11px;margin-left:6px;\">★ {rec.Rating.Value.ToString("0.0", GermanCulture)}</span>";
                ratingHtml = extUrl != null
                    ? $"<a href=\"{extUrl}\" target=\"_blank\" rel=\"noopener noreferrer\" style=\"text-decoration:none;\">{ratingInner}</a>"
                    : ratingInner;
            }
            var typeLabel = string.Equals(rec.MediaType, "Series", StringComparison.OrdinalIgnoreCase)
                ? (isDe ? "Serie" : "Series")
                : (isDe ? "Film" : "Movie");
            var typeBadge = $"<span style=\"background:#7c3aed;color:#ffffff;padding:2px 7px;border-radius:4px;font-size:11px;font-weight:bold;margin-right:6px;\">{typeLabel}</span>";
            var posterCell = !string.IsNullOrWhiteSpace(rec.PosterUrl)
                ? $"<td width=\"76\" valign=\"top\" style=\"padding:12px 0 12px 12px;\"><a href=\"{link}\"><img src=\"{WebUtility.HtmlEncode(rec.PosterUrl)}\" alt=\"{WebUtility.HtmlEncode(rec.Title)}\" width=\"64\" height=\"96\" style=\"display:block;border-radius:6px;object-fit:cover;background:#1e293b;\" /></a></td>"
                : string.Empty;

            sb.Append($"""
  <table role="presentation" class="jf-item" width="100%" cellspacing="0" cellpadding="0" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;margin-bottom:12px;">
    <tr>
      {posterCell}
      <td valign="top" style="padding:12px 14px;">
        <div style="margin-bottom:6px;">
          {typeBadge}{yearHtml}{ratingHtml}
        </div>
        <div style="font-size:16px;font-weight:bold;margin-bottom:6px;">
          <a href="{link}" class="jf-title" style="color:#0f172a;text-decoration:none;">{WebUtility.HtmlEncode(rec.Title)}</a>
        </div>
        <div class="jf-text" style="font-size:13px;color:#334155;line-height:1.4;">{WebUtility.HtmlEncode(rec.Reason)}</div>
      </td>
    </tr>
  </table>
""");
        }
        sb.Append("</td></tr>");
    }
}
