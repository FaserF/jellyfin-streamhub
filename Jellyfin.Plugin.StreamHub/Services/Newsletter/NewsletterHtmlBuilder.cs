using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

internal sealed record NewsletterEntry(
    string Id,
    string Title,
    string Source,
    int? ProductionYear,
    double? Rating,
    DateTime AddedUtc,
    string Overview,
    string? PosterUrl,
    string? MediaUrl,
    string? CollectionName = null,
    string? SubtitleDetail = null,
    string? ExternalInfoUrl = null,
    IReadOnlyList<string>? Genres = null,
    int? AiMatchPercent = null);

internal sealed record NewsletterRecommendation(
    string Title,
    string MediaType,
    int? Year,
    double? Rating,
    string? PosterUrl,
    string? MediaUrl,
    string? ExternalInfoUrl,
    string Reason);

internal static partial class NewsletterHtmlBuilder
{
    private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
    private static readonly Regex SequelSuffixRegex = new(@"\s*(?::\s*Part\s+\d+|Part\s+\d+|\s+\d{1,2}|\s+[IVX]{1,4})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string BuildSubject(
        Configuration.PluginConfiguration config,
        int totalMovies,
        int totalSeries,
        int moviesJellyfin,
        int moviesEmby,
        int seriesJellyfin,
        int seriesEmby,
        DateTime periodStartUtc,
        DateTime periodEndUtc)
    {
        var title = string.IsNullOrWhiteSpace(config.NewsletterEmailTitle) ? "Media Highlights" : config.NewsletterEmailTitle;
        var subjTmpl = string.IsNullOrWhiteSpace(config.NewsletterEmailSubject) ? "{{Title}} · {{PeriodEnd}}" : config.NewsletterEmailSubject;
        var vars = BuildVarMap(title, string.Empty, periodStartUtc, periodEndUtc, totalMovies, totalSeries, moviesJellyfin, moviesEmby, seriesJellyfin, seriesEmby, config.NewsletterJellyfinUrl, config.NewsletterCtaLabel, config.NewsletterEmailFooterText, string.Empty, string.Empty, 0, 0);
        return ApplyVariables(subjTmpl, vars, htmlEncodeValues: false);
    }

    internal static string BuildHtml(
        IReadOnlyList<NewsletterEntry> movies,
        IReadOnlyList<NewsletterEntry> series,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        string? jellyfinUrl,
        int maxDisplayedItems,
        Configuration.PluginConfiguration? config = null,
        IReadOnlyList<NewsletterRecommendation>? recommendations = null,
        string? recipientUsername = null)
    {
        var maxItems = maxDisplayedItems > 0 ? maxDisplayedItems : 12;
        var movieJellyfinCount = movies.Count(m => string.Equals(m.Source, "Jellyfin", StringComparison.OrdinalIgnoreCase));
        var movieEmbyCount = movies.Count(m => string.Equals(m.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        var seriesJellyfinCount = series.Count(s => string.Equals(s.Source, "Jellyfin", StringComparison.OrdinalIgnoreCase));
        var seriesEmbyCount = series.Count(s => string.Equals(s.Source, "Emby", StringComparison.OrdinalIgnoreCase));

        var groupedMovies = GroupMovieFranchises(movies);
        var sortMode = config?.NewsletterHighlightSortMode ?? "rating_newest";
        var sortByAiMatch = config?.NewsletterEnableAiPersonalization == true && config.NewsletterAiSortByMatch;
        var movieHighlights = SelectHighlights(groupedMovies, maxItems, sortMode, sortByAiMatch);
        var seriesHighlights = SelectHighlights(series, maxItems, sortMode, sortByAiMatch);

        var remainingMovies = Math.Max(0, groupedMovies.Count - movieHighlights.Count);
        var remainingSeries = Math.Max(0, series.Count - seriesHighlights.Count);

        var titleText = !string.IsNullOrWhiteSpace(config?.NewsletterEmailTitle) ? config!.NewsletterEmailTitle : "Media Highlights";
        var subtitleTmpl = !string.IsNullOrWhiteSpace(config?.NewsletterEmailSubtitle) ? config!.NewsletterEmailSubtitle : "New additions from {{PeriodStart}} to {{PeriodEnd}}";
        var ctaText = !string.IsNullOrWhiteSpace(config?.NewsletterCtaLabel) ? config!.NewsletterCtaLabel : "Discover now";
        var footerText = !string.IsNullOrWhiteSpace(config?.NewsletterEmailFooterText) ? config!.NewsletterEmailFooterText : "Automated Media Newsletter";

        var isDe = string.Equals(config?.NewsletterLanguage, "de", StringComparison.OrdinalIgnoreCase);
        var hasMultipleSources = movies.Concat(series).Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
            || movies.Concat(series).Any(x => !string.Equals(x.Source, "Local", StringComparison.OrdinalIgnoreCase));
        var moviesSectionSb = new StringBuilder();
        if (movieHighlights.Count > 0)
        {
            AppendSection(moviesSectionSb, isDe ? "Film-Highlights" : "Movie Highlights", movieHighlights, remainingMovies, hasMultipleSources, isDe);
        }

        var seriesSectionSb = new StringBuilder();
        if (seriesHighlights.Count > 0)
        {
            AppendSection(seriesSectionSb, isDe ? "Serien-Highlights" : "Series Highlights", seriesHighlights, remainingSeries, hasMultipleSources, isDe);
        }

        var vars = BuildVarMap(
            titleText,
            subtitleTmpl,
            periodStartUtc,
            periodEndUtc,
            movies.Count,
            series.Count,
            movieJellyfinCount,
            movieEmbyCount,
            seriesJellyfinCount,
            seriesEmbyCount,
            jellyfinUrl,
            ctaText,
            footerText,
            moviesSectionSb.ToString(),
            seriesSectionSb.ToString(),
            remainingMovies,
            remainingSeries);

        if (!string.IsNullOrWhiteSpace(config?.NewsletterCustomHtmlTemplate))
        {
            return ApplyVariables(config!.NewsletterCustomHtmlTemplate, vars, htmlEncodeValues: true, rawHtmlKeys: new[] { "MovieHighlightsHtml", "SeriesHighlightsHtml" });
        }

        var resolvedSubtitle = ApplyVariables(subtitleTmpl, vars, htmlEncodeValues: false);
        if (!string.IsNullOrWhiteSpace(recipientUsername))
        {
            var prefix = isDe ? $"Für {recipientUsername.Trim()}" : $"For {recipientUsername.Trim()}";
            resolvedSubtitle = $"{prefix} · {resolvedSubtitle}";
        }
        var resolvedFooter = ApplyVariables(footerText, vars, htmlEncodeValues: false);

        var sb = new StringBuilder();
        sb.Append("""
<!doctype html>
<html lang="de" dir="ltr">
<head>
<meta charset="UTF-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<meta name="color-scheme" content="light dark" />
<meta name="supported-color-schemes" content="light dark" />
<title>Media Highlights</title>
<style>
  :root { color-scheme: light dark; supported-color-schemes: light dark; }
  .jf-bg { background-color: #f1f5f9 !important; color: #0f172a !important; }
  .jf-card { background-color: #ffffff !important; border-color: #e2e8f0 !important; }
  .jf-item { background-color: #f8fafc !important; border: 1px solid #e2e8f0 !important; }
  .jf-heading { color: #0f172a !important; border-bottom-color: #e2e8f0 !important; }
  .jf-title { color: #0f172a !important; }
  .jf-text { color: #334155 !important; }
  .jf-muted { color: #64748b !important; }
  @media (prefers-color-scheme: dark) {
    .jf-bg { background-color: #0b0e14 !important; color: #e5e7eb !important; }
    .jf-card { background-color: #141820 !important; border-color: #252b38 !important; }
    .jf-item { background-color: #1b202b !important; border: 1px solid #2a3140 !important; }
    .jf-heading { color: #f8fafc !important; border-bottom-color: #252b38 !important; }
    .jf-title { color: #ffffff !important; }
    .jf-text { color: #cbd5e1 !important; }
    .jf-muted { color: #94a3b8 !important; }
  }
</style>
</head>
<body class="jf-bg" style="margin:0;padding:0;background-color:#f1f5f9;color:#0f172a;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;">
<table role="presentation" class="jf-bg" width="100%" cellspacing="0" cellpadding="0" style="background-color:#f1f5f9;padding:24px 12px;">
<tr><td align="center">
<table role="presentation" class="jf-card" width="100%" cellspacing="0" cellpadding="0" style="max-width:640px;background-color:#ffffff;border-radius:14px;border:1px solid #e2e8f0;overflow:hidden;">
""");

        sb.Append($"""
<tr><td style="padding:28px 24px 20px;text-align:center;background:linear-gradient(135deg,#aa5cc3,#00a4dc);">
  <h1 style="margin:0 0 8px;font-size:24px;color:#ffffff;">{WebUtility.HtmlEncode(titleText)}</h1>
  <p style="margin:0;font-size:14px;color:#f1f5f9;">{WebUtility.HtmlEncode(resolvedSubtitle)}</p>
</td></tr>
""");

        var hasOtherSources = movies.Concat(series).Any(x =>
            !string.Equals(x.Source, "Jellyfin", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(x.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        var movieBreakdown = hasOtherSources
            ? FormatSourceBreakdown(movies)
            : (hasMultipleSources ? $"Jellyfin: {movieJellyfinCount} · Emby: {movieEmbyCount}" : string.Empty);
        var seriesBreakdown = hasOtherSources
            ? FormatSourceBreakdown(series)
            : (hasMultipleSources ? $"Jellyfin: {seriesJellyfinCount} · Emby: {seriesEmbyCount}" : string.Empty);
        var movieSubHtml = !string.IsNullOrWhiteSpace(movieBreakdown)
            ? $"<div class=\"jf-muted\" style=\"font-size:12px;color:#64748b;margin-top:4px;\">{movieBreakdown}</div>"
            : string.Empty;
        var seriesSubHtml = !string.IsNullOrWhiteSpace(seriesBreakdown)
            ? $"<div class=\"jf-muted\" style=\"font-size:12px;color:#64748b;margin-top:4px;\">{seriesBreakdown}</div>"
            : string.Empty;
        var movieCountLabel = isDe ? "neue Filme" : "new movies";
        var seriesCountLabel = isDe ? "neue Serien" : "new series";
        sb.Append($"""
<tr><td style="padding:18px 24px 8px;">
  <table role="presentation" width="100%" cellspacing="0" cellpadding="0">
    <tr>
      <td width="50%" style="padding:8px;vertical-align:top;">
        <div class="jf-item" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:12px;text-align:center;">
          <div style="font-size:22px;font-weight:bold;color:#00a4dc;">{movies.Count} {movieCountLabel}</div>
          {movieSubHtml}
        </div>
      </td>
      <td width="50%" style="padding:8px;vertical-align:top;">
        <div class="jf-item" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:12px;text-align:center;">
          <div style="font-size:22px;font-weight:bold;color:#aa5cc3;">{series.Count} {seriesCountLabel}</div>
          {seriesSubHtml}
        </div>
      </td>
    </tr>
  </table>
</td></tr>
""");

        sb.Append(moviesSectionSb);
        sb.Append(seriesSectionSb);
        if (recommendations is { Count: > 0 })
        {
            AppendRecommendationsSection(sb, recommendations, isDe);
        }

        var safeUrl = !string.IsNullOrWhiteSpace(jellyfinUrl) ? WebUtility.HtmlEncode(jellyfinUrl.TrimEnd('/')) : "#";
        var seerrRaw = !string.IsNullOrWhiteSpace(config?.NewsletterSeerrUrl)
            ? config!.NewsletterSeerrUrl.Trim()
            : (!string.IsNullOrWhiteSpace(config?.SeerrUrl) && config!.SeerrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? config.SeerrUrl.Trim()
                : string.Empty);
        var seerrPrompt = isDe ? "Fehlt dir ein Film oder eine Serie?" : "Missing a movie or series?";
        var seerrLinkLabel = isDe ? "Jetzt über Seerr beantragen →" : "Request it on Seerr →";
        var seerrHtml = !string.IsNullOrWhiteSpace(seerrRaw)
            ? $"<p class=\"jf-text\" style=\"margin:16px 0 0;font-size:13px;color:#334155;\">{seerrPrompt} <a href=\"{WebUtility.HtmlEncode(seerrRaw.TrimEnd('/'))}\" style=\"color:#00a4dc;font-weight:bold;text-decoration:none;\">{seerrLinkLabel}</a></p>"
            : string.Empty;
        var footerLine = !string.IsNullOrWhiteSpace(resolvedFooter)
            ? $"<p class=\"jf-muted\" style=\"margin:14px 0 0;font-size:11px;color:#64748b;\">{WebUtility.HtmlEncode(resolvedFooter)}</p>"
            : string.Empty;

        sb.Append($"""
<tr><td class="jf-item" style="padding:22px 24px;text-align:center;border-top:1px solid #e2e8f0;background-color:#f8fafc;">
  <a href="{safeUrl}" style="display:inline-block;padding:12px 26px;background:linear-gradient(135deg,#aa5cc3,#00a4dc);color:#ffffff;text-decoration:none;border-radius:8px;font-weight:bold;font-size:14px;">{WebUtility.HtmlEncode(ctaText)}</a>
  {seerrHtml}
  {footerLine}
</td></tr>
</table>
</td></tr>
</table>
</body>
</html>
""");

        return sb.ToString();
    }

    private static Dictionary<string, string> BuildVarMap(
        string title,
        string subtitle,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        int totalMovies,
        int totalSeries,
        int moviesJellyfin,
        int moviesEmby,
        int seriesJellyfin,
        int seriesEmby,
        string? serverUrl,
        string ctaLabel,
        string footerText,
        string movieHighlightsHtml,
        string seriesHighlightsHtml,
        int remainingMovies,
        int remainingSeries)
    {
        var days = Math.Max(1, (int)Math.Round((periodEndUtc - periodStartUtc).TotalDays));
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Title"] = title,
            ["Subtitle"] = subtitle,
            ["PeriodStart"] = periodStartUtc.ToLocalTime().ToString("dd.MM.yyyy", GermanCulture),
            ["PeriodEnd"] = periodEndUtc.ToLocalTime().ToString("dd.MM.yyyy", GermanCulture),
            ["PeriodDays"] = days.ToString(CultureInfo.InvariantCulture),
            ["TotalMovies"] = totalMovies.ToString(CultureInfo.InvariantCulture),
            ["TotalSeries"] = totalSeries.ToString(CultureInfo.InvariantCulture),
            ["MoviesJellyfin"] = moviesJellyfin.ToString(CultureInfo.InvariantCulture),
            ["MoviesEmby"] = moviesEmby.ToString(CultureInfo.InvariantCulture),
            ["SeriesJellyfin"] = seriesJellyfin.ToString(CultureInfo.InvariantCulture),
            ["SeriesEmby"] = seriesEmby.ToString(CultureInfo.InvariantCulture),
            ["ServerUrl"] = string.IsNullOrWhiteSpace(serverUrl) ? "#" : serverUrl.TrimEnd('/'),
            ["CtaLabel"] = string.IsNullOrWhiteSpace(ctaLabel) ? "Discover now" : ctaLabel,
            ["FooterText"] = string.IsNullOrWhiteSpace(footerText) ? "Automated Media Newsletter" : footerText,
            ["MovieHighlightsHtml"] = movieHighlightsHtml,
            ["SeriesHighlightsHtml"] = seriesHighlightsHtml,
            ["RemainingMoviesCount"] = remainingMovies.ToString(CultureInfo.InvariantCulture),
            ["RemainingSeriesCount"] = remainingSeries.ToString(CultureInfo.InvariantCulture),
            ["DateFormat"] = "TT.MM.JJJJ"
        };
    }

    private static string ApplyVariables(
        string template,
        IReadOnlyDictionary<string, string> vars,
        bool htmlEncodeValues,
        IReadOnlyCollection<string>? rawHtmlKeys = null)
    {
        var result = template;
        foreach (var (key, val) in vars)
        {
            var encoded = htmlEncodeValues && (rawHtmlKeys == null || !rawHtmlKeys.Contains(key))
                ? WebUtility.HtmlEncode(val)
                : val;
            result = result.Replace($"{{{{{key}}}}}", encoded, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

}
