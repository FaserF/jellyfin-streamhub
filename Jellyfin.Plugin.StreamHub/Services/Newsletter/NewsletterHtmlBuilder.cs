using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Models;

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
    int? AiMatchPercent = null,
    int NewEpisodeCount = 0,
    string? EpisodeRange = null,
    bool IsAnime = false,
    int? TmdbId = null);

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
    private const string DefaultEnTitle = "Media Highlights";
    private const string DefaultEnSubtitle = "New additions from {{PeriodStart}} to {{PeriodEnd}}";
    private const string DefaultEnCta = "Discover now";
    private const string DefaultEnFooter = "Automated Media Newsletter";
    private const string DefaultDeSubject = "{{Title}} ({{TotalMovies}} Filme, {{TotalSeries}} Serien) | {{PeriodEnd}}";
    private const string DefaultEnSubject = "{{Title}} ({{TotalMovies}} Movies, {{TotalSeries}} Series) | {{PeriodEnd}}";

    private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
    private static readonly Regex SequelSuffixRegex = new(@"\s*(?::\s*Part\s+\d+|Part\s+\d+|\s+\d{1,2}|\s+[IVX]{1,4})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static bool IsLocalJellyfinSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return true;
        }

        var trimmed = source.Trim();
        return string.Equals(trimmed, "Local", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Jellyfin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "AnimeKai", StringComparison.OrdinalIgnoreCase);
    }

    internal static string BuildSubject(
        Configuration.PluginConfiguration config,
        int totalMovies,
        int totalSeries,
        int moviesJellyfin,
        int moviesEmby,
        int seriesJellyfin,
        int seriesEmby,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        string? languageOverride = null)
    {
        var isDe = IsGerman(languageOverride ?? config.NewsletterLanguage);
        var title = ResolveLocalizedTitle(config.NewsletterEmailTitle, isDe);
        var subjTmpl = string.IsNullOrWhiteSpace(config.NewsletterEmailSubject)
            ? (isDe ? DefaultDeSubject : DefaultEnSubject)
            : (!isDe && string.Equals(config.NewsletterEmailSubject.Trim(), DefaultDeSubject, StringComparison.Ordinal)
                ? DefaultEnSubject
                : config.NewsletterEmailSubject);
        var vars = BuildVarMap(
            title,
            string.Empty,
            periodStartUtc,
            periodEndUtc,
            totalMovies,
            totalSeries,
            moviesJellyfin,
            moviesEmby,
            seriesJellyfin,
            seriesEmby,
            config.NewsletterJellyfinUrl,
            ResolveLocalizedCta(config.NewsletterCtaLabel, isDe),
            ResolveLocalizedFooter(config.NewsletterEmailFooterText, isDe),
            string.Empty,
            string.Empty,
            0,
            0,
            isDe);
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
        string? recipientUsername = null,
        string? languageOverride = null,
        string? selfServiceUrl = null,
        string? unsubscribeUrl = null,
        WeeklyDigestResponse? weeklyDigest = null)
    {
        var maxItems = maxDisplayedItems > 0 ? maxDisplayedItems : 12;
        var isDe = IsGerman(languageOverride ?? config?.NewsletterLanguage);

        var movieJellyfinCount = movies.Count(m => IsLocalJellyfinSource(m.Source));
        var movieEmbyCount = movies.Count(m => string.Equals(m.Source, "Emby", StringComparison.OrdinalIgnoreCase));
        var seriesJellyfinCount = series.Count(s => IsLocalJellyfinSource(s.Source));
        var seriesEmbyCount = series.Count(s => string.Equals(s.Source, "Emby", StringComparison.OrdinalIgnoreCase));

        var groupedMovies = GroupMovieFranchises(movies, isDe);
        var sortMode = config?.NewsletterHighlightSortMode ?? "rating_newest";
        var sortByAiMatch = config?.NewsletterEnableAiPersonalization == true && config.NewsletterAiSortByMatch;
        var orderedMovies = OrderHighlights(groupedMovies, maxItems, sortMode, sortByAiMatch);
        var orderedSeries = OrderHighlights(series, maxItems, sortMode, sortByAiMatch);

        var movieHighlights = orderedMovies.Take(maxItems).ToList();
        var overflowMovies = orderedMovies.Skip(maxItems).ToList();
        var seriesHighlights = orderedSeries.Take(maxItems).ToList();
        var overflowSeries = orderedSeries.Skip(maxItems).ToList();

        var titleText = ResolveLocalizedTitle(config?.NewsletterEmailTitle, isDe);
        var subtitleTmpl = ResolveLocalizedSubtitle(config?.NewsletterEmailSubtitle, isDe);
        var ctaText = ResolveLocalizedCta(config?.NewsletterCtaLabel, isDe);
        var footerText = ResolveLocalizedFooter(config?.NewsletterEmailFooterText, isDe);

        var hasMultipleSources = movies.Concat(series).Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
            || movies.Concat(series).Any(x => !string.Equals(x.Source, "Local", StringComparison.OrdinalIgnoreCase));

        var moviesSectionSb = new StringBuilder();
        if (movieHighlights.Count > 0)
        {
            AppendSection(moviesSectionSb, isDe ? "Neue Filme" : "New Movies", movieHighlights, overflowMovies.Count, hasMultipleSources, isDe);
        }

        var seriesSectionSb = new StringBuilder();
        if (seriesHighlights.Count > 0)
        {
            AppendSection(seriesSectionSb, isDe ? "Neue Serien & Folgen" : "New Series & Episodes", seriesHighlights, overflowSeries.Count, hasMultipleSources, isDe);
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
            overflowMovies.Count,
            overflowSeries.Count,
            isDe);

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
        var htmlLang = isDe ? "de" : "en";

        var sb = new StringBuilder();
        sb.Append($$"""
<!doctype html>
<html lang="{{htmlLang}}" dir="ltr">
<head>
<meta charset="UTF-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<meta name="color-scheme" content="light dark" />
<meta name="supported-color-schemes" content="light dark" />
<title>{{WebUtility.HtmlEncode(titleText)}}</title>
<style>
  :root { color-scheme: light dark; supported-color-schemes: light dark; }
  .jf-bg { background-color: #f1f5f9 !important; color: #0f172a !important; }
  .jf-card { background-color: #ffffff !important; border-color: #e2e8f0 !important; }
  .jf-item { background-color: #f8fafc !important; border: 1px solid #e2e8f0 !important; }
  .jf-heading { color: #0f172a !important; border-bottom-color: #e2e8f0 !important; }
  .jf-title { color: #0f172a !important; }
  .jf-text { color: #334155 !important; }
  .jf-muted { color: #64748b !important; }
  .jf-link { color: #0284c7 !important; }
  @media (prefers-color-scheme: dark) {
    .jf-bg { background-color: #0b0e14 !important; color: #e5e7eb !important; }
    .jf-card { background-color: #141820 !important; border-color: #252b38 !important; }
    .jf-item { background-color: #1b202b !important; border: 1px solid #2a3140 !important; }
    .jf-heading { color: #f8fafc !important; border-bottom-color: #252b38 !important; }
    .jf-title { color: #ffffff !important; }
    .jf-text { color: #cbd5e1 !important; }
    .jf-muted { color: #94a3b8 !important; }
    .jf-link { color: #38bdf8 !important; }
  }
</style>
</head>
<body class="jf-bg" style="margin:0;padding:0;background-color:#f1f5f9;color:#0f172a;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;">
<table role="presentation" class="jf-bg" width="100%" cellspacing="0" cellpadding="0" style="background-color:#f1f5f9;padding:24px 12px;">
<tr><td align="center">
<table role="presentation" class="jf-card" width="100%" cellspacing="0" cellpadding="0" style="max-width:640px;background-color:#ffffff;border-radius:14px;border:1px solid #e2e8f0;overflow:hidden;">
<tr><td style="padding:28px 24px 20px;text-align:center;background:linear-gradient(135deg,#aa5cc3,#00a4dc);">
  <h1 style="margin:0 0 8px;font-size:24px;letter-spacing:-0.02em;color:#ffffff;">{{WebUtility.HtmlEncode(titleText)}}</h1>
  <p style="margin:0;font-size:14px;color:#f1f5f9;">{{WebUtility.HtmlEncode(resolvedSubtitle)}}</p>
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

        var hasPersonalDigest = weeklyDigest != null &&
            (weeklyDigest.NewInJellyfinForYou.Count > 0 ||
             weeklyDigest.NewEpisodesForYou.Count > 0 ||
             weeklyDigest.WeekendGemsAndSeerr.Count > 0);

        if (hasPersonalDigest)
        {
            var curatedCount = Math.Min(weeklyDigest!.NewInJellyfinForYou.Count, 8);
            var catchUpCount = Math.Min(weeklyDigest.NewEpisodesForYou.Count, 6);
            var leftLabel = isDe ? "für dich kuratiert" : "curated for you";
            var rightLabel = isDe ? "Serien mit neuen Folgen" : "series with new episodes";
            sb.Append($"""
<tr><td style="padding:18px 24px 8px;">
  <table role="presentation" width="100%" cellspacing="0" cellpadding="0">
    <tr>
      <td width="50%" style="padding:6px;vertical-align:top;">
        <div class="jf-item" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:12px;text-align:center;">
          <div style="font-size:20px;font-weight:bold;color:#059669;">{curatedCount} {leftLabel}</div>
        </div>
      </td>
      <td width="50%" style="padding:6px;vertical-align:top;">
        <div class="jf-item" style="background-color:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:12px;text-align:center;">
          <div style="font-size:20px;font-weight:bold;color:#0284c7;">{catchUpCount} {rightLabel}</div>
        </div>
      </td>
    </tr>
  </table>
</td></tr>
""");
            AppendPersonalizedDigestSections(sb, weeklyDigest, config, jellyfinUrl, isDe);
        }
        else
        {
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
            if (overflowMovies.Count > 0 || overflowSeries.Count > 0)
            {
                AppendMoreAdditionsSection(sb, overflowMovies.Take(10).ToList(), overflowSeries.Take(10).ToList(), isDe);
            }

            if (recommendations is { Count: > 0 })
            {
                AppendRecommendationsSection(sb, recommendations, isDe);
            }
        }

        AppendFooter(sb, jellyfinUrl, ctaText, resolvedFooter, config, selfServiceUrl, unsubscribeUrl, isDe);
        return sb.ToString();
    }

    private static bool IsGerman(string? lang) =>
        string.Equals(lang?.Trim(), "de", StringComparison.OrdinalIgnoreCase);

    private static string ResolveLocalizedTitle(string? configured, bool isDe)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return isDe ? "Medien-Highlights" : DefaultEnTitle;
        }

        return isDe && string.Equals(configured.Trim(), DefaultEnTitle, StringComparison.OrdinalIgnoreCase)
            ? "Medien-Highlights"
            : configured.Trim();
    }

    private static string ResolveLocalizedSubtitle(string? configured, bool isDe)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return isDe ? "Neuzugänge vom {{PeriodStart}} bis {{PeriodEnd}}" : DefaultEnSubtitle;
        }

        return isDe && string.Equals(configured.Trim(), DefaultEnSubtitle, StringComparison.OrdinalIgnoreCase)
            ? "Neuzugänge vom {{PeriodStart}} bis {{PeriodEnd}}"
            : configured.Trim();
    }

    private static string ResolveLocalizedCta(string? configured, bool isDe)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return isDe ? "Jetzt ansehen" : "Watch now";
        }

        return isDe && string.Equals(configured.Trim(), DefaultEnCta, StringComparison.OrdinalIgnoreCase)
            ? "Jetzt ansehen"
            : configured.Trim();
    }

    private static string ResolveLocalizedFooter(string? configured, bool isDe)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return isDe ? "Automatischer Medien-Newsletter" : DefaultEnFooter;
        }

        return isDe && string.Equals(configured.Trim(), DefaultEnFooter, StringComparison.OrdinalIgnoreCase)
            ? "Automatischer Medien-Newsletter"
            : configured.Trim();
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
        int remainingSeries,
        bool isDe)
    {
        var days = Math.Max(1, (int)Math.Round((periodEndUtc - periodStartUtc).TotalDays));
        var startStr = isDe
            ? periodStartUtc.ToLocalTime().ToString("dd.MM.yyyy", GermanCulture)
            : periodStartUtc.ToLocalTime().ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);
        var endStr = isDe
            ? periodEndUtc.ToLocalTime().ToString("dd.MM.yyyy", GermanCulture)
            : periodEndUtc.ToLocalTime().ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Title"] = title,
            ["Subtitle"] = subtitle,
            ["PeriodStart"] = startStr,
            ["PeriodEnd"] = endStr,
            ["PeriodDays"] = days.ToString(CultureInfo.InvariantCulture),
            ["TotalMovies"] = totalMovies.ToString(CultureInfo.InvariantCulture),
            ["TotalSeries"] = totalSeries.ToString(CultureInfo.InvariantCulture),
            ["MoviesJellyfin"] = moviesJellyfin.ToString(CultureInfo.InvariantCulture),
            ["MoviesEmby"] = moviesEmby.ToString(CultureInfo.InvariantCulture),
            ["SeriesJellyfin"] = seriesJellyfin.ToString(CultureInfo.InvariantCulture),
            ["SeriesEmby"] = seriesEmby.ToString(CultureInfo.InvariantCulture),
            ["ServerUrl"] = string.IsNullOrWhiteSpace(serverUrl) ? "#" : serverUrl.TrimEnd('/'),
            ["CtaLabel"] = string.IsNullOrWhiteSpace(ctaLabel) ? (isDe ? "Jetzt ansehen" : "Watch now") : ctaLabel,
            ["FooterText"] = string.IsNullOrWhiteSpace(footerText) ? (isDe ? "Automatischer Medien-Newsletter" : DefaultEnFooter) : footerText,
            ["MovieHighlightsHtml"] = movieHighlightsHtml,
            ["SeriesHighlightsHtml"] = seriesHighlightsHtml,
            ["RemainingMoviesCount"] = remainingMovies.ToString(CultureInfo.InvariantCulture),
            ["RemainingSeriesCount"] = remainingSeries.ToString(CultureInfo.InvariantCulture),
            ["DateFormat"] = isDe ? "TT.MM.JJJJ" : "MMM dd, yyyy"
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
