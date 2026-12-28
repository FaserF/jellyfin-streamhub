using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Consumet;

internal static partial class ConsumetMetadataEnricher
{
    internal static async Task DownloadArtworkIfMissingAsync(
        HttpClient httpClient,
        string showDir,
        string? posterUrl,
        string? bannerUrl,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        await TryDownloadAsync(httpClient, posterUrl, Path.Combine(showDir, "poster.jpg"), logger, cancellationToken).ConfigureAwait(false);
        await TryDownloadAsync(httpClient, bannerUrl, Path.Combine(showDir, "backdrop.jpg"), logger, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(string? ImdbId, string? TmdbId, string? TvdbId, string? Poster, string? Banner, int? SeasonNumber)> FetchAniZipAsync(
        HttpClient httpClient,
        int aniListId,
        Dictionary<int, EnrichedEpisodeMeta> episodes,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.ani.zip/mappings?anilist_id={aniListId}");
            req.Headers.TryAddWithoutValidation("User-Agent", "AnimeKai-Jellyfin/1.0");
            using var resp = await httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (null, null, null, null, null, null);
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            var root = doc.RootElement;

            string? imdbId = null;
            string? tmdbId = null;
            string? tvdbId = null;
            if (root.TryGetProperty("mappings", out var mapEl) && mapEl.ValueKind == JsonValueKind.Object)
            {
                imdbId = GetStr(mapEl, "imdb_id");
                tmdbId = GetIntOrStr(mapEl, "themoviedb_id");
                tvdbId = GetIntOrStr(mapEl, "thetvdb_id");
            }

            string? poster = null;
            string? banner = null;
            if (root.TryGetProperty("images", out var imgEl) && imgEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var img in imgEl.EnumerateArray())
                {
                    var coverType = GetStr(img, "coverType");
                    var url = GetStr(img, "url");
                    if (string.Equals(coverType, "Poster", StringComparison.OrdinalIgnoreCase))
                    {
                        poster ??= url;
                    }
                    else if (string.Equals(coverType, "Fanart", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(coverType, "Banner", StringComparison.OrdinalIgnoreCase))
                    {
                        banner ??= url;
                    }
                }
            }

            int? seasonNumber = null;
            if (root.TryGetProperty("episodes", out var epsEl) && epsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in epsEl.EnumerateObject())
                {
                    if (!int.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epNum) || epNum <= 0)
                    {
                        continue;
                    }

                    var epObj = prop.Value;
                    if (!seasonNumber.HasValue && epObj.TryGetProperty("seasonNumber", out var snEl) && snEl.TryGetInt32(out var snVal) && snVal > 0)
                    {
                        seasonNumber = snVal;
                    }
                    string? epTitle = null;
                    if (epObj.TryGetProperty("title", out var epTitleEl) && epTitleEl.ValueKind == JsonValueKind.Object)
                    {
                        epTitle = GetStr(epTitleEl, "en") ?? GetStr(epTitleEl, "x-jat") ?? GetStr(epTitleEl, "de") ?? GetStr(epTitleEl, "ja");
                    }

                    var overview = GetStr(epObj, "overview") ?? GetStr(epObj, "summary");
                    var airDate = GetStr(epObj, "airDate") ?? GetStr(epObj, "airdate");
                    var image = GetStr(epObj, "image");
                    double? epRating = double.TryParse(GetStr(epObj, "rating"), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0 ? r : null;

                    episodes[epNum] = new EnrichedEpisodeMeta(epTitle, overview, airDate, image, epRating);
                }
            }

            return (imdbId, tmdbId, tvdbId, poster, banner, seasonNumber);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "ani.zip lookup failed for AniList {Id}", aniListId);
            return (null, null, null, null, null, null);
        }
    }

    private static async Task TryDownloadAsync(HttpClient httpClient, string? url, string destPath, ILogger logger, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url) || (File.Exists(destPath) && new FileInfo(destPath).Length > 1024))
        {
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var bytes = await httpClient.GetByteArrayAsync(url, cts.Token).ConfigureAwait(false);
            if (bytes.Length > 1024)
            {
                await File.WriteAllBytesAsync(destPath, bytes, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not download artwork {Url} to {Dest}", url, destPath);
        }
    }

    internal static string BuildConsumetStrmUrl(string episodeId, string baseUrl, string provider, string? publicServerUrl)
    {
        var publicBase = !string.IsNullOrWhiteSpace(publicServerUrl) ? publicServerUrl.TrimEnd('/') : string.Empty;
        return !string.IsNullOrWhiteSpace(publicBase)
            ? $"{publicBase}/AnimeKai/Stream/consumet/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(episodeId)}.mkv"
            : $"{baseUrl.TrimEnd('/')}/anime/{Uri.EscapeDataString(provider)}/stream/{Uri.EscapeDataString(episodeId)}/master.m3u8";
    }

    internal static async Task WriteMultiVersionStrmAsync(string dir, string baseName, string baseStreamUrl, bool hasDub, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(baseStreamUrl))
        {
            return;
        }

        var taggedSingleBase = Jellyfin.Plugin.StreamHub.Services.StrmNamingHelper.BuildTaggedStrmBaseName(baseName, hasDub, hasSub: true);
        var single = Path.Combine(dir, $"{taggedSingleBase}.strm");
        var cleanBase = Regex.Replace(baseStreamUrl, @"[?&]category=(?:sub|dub)$", string.Empty, RegexOptions.IgnoreCase).Trim();
        if (string.IsNullOrWhiteSpace(cleanBase))
        {
            return;
        }
        var splitMulti = hasDub && (Plugin.Instance?.Configuration?.EnableMultiVersionFiles == true);
        if (!splitMulti)
        {
            var oldUntagged = Path.Combine(dir, $"{baseName}.strm");
            var allowRenameInPlace = Jellyfin.Plugin.StreamHub.Services.StrmNamingHelper.IsAllowedRetroactiveRenamePath(dir);
            if (!allowRenameInPlace && File.Exists(oldUntagged))
            {
                // Preserve existing untagged .strm path outside /data/animekai/ to keep Jellyfin BaseItem GUIDs and UserData intact.
                await Jellyfin.Plugin.StreamHub.Services.AnimeStorageLinker.WriteIfChangedAsync(oldUntagged, cleanBase, ct).ConfigureAwait(false);
                return;
            }

            await Jellyfin.Plugin.StreamHub.Services.AnimeStorageLinker.WriteIfChangedAsync(single, cleanBase, ct).ConfigureAwait(false);
            if (allowRenameInPlace && !string.Equals(oldUntagged, single, StringComparison.OrdinalIgnoreCase) && File.Exists(oldUntagged))
            {
                File.Delete(oldUntagged);
            }
            var oldDub = Path.Combine(dir, $"{baseName} - [English (Dub)].strm");
            var oldSub = Path.Combine(dir, $"{baseName} - [Japanese (Sub)].strm");
            if (allowRenameInPlace && File.Exists(oldDub)) File.Delete(oldDub);
            if (allowRenameInPlace && File.Exists(oldSub)) File.Delete(oldSub);
            return;
        }

        var sep = cleanBase.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var dubBase = Jellyfin.Plugin.StreamHub.Services.StrmNamingHelper.BuildTaggedStrmBaseName($"{baseName} - [English (Dub)]", hasDub: true, hasSub: true);
        var subBase = Jellyfin.Plugin.StreamHub.Services.StrmNamingHelper.BuildTaggedStrmBaseName($"{baseName} - [Japanese (Sub)]", hasDub: false, hasSub: true);
        var dubFile = Path.Combine(dir, $"{dubBase}.strm");
        var subFile = Path.Combine(dir, $"{subBase}.strm");
        await Jellyfin.Plugin.StreamHub.Services.AnimeStorageLinker.WriteIfChangedAsync(dubFile, $"{cleanBase}{sep}category=dub", ct).ConfigureAwait(false);
        await Jellyfin.Plugin.StreamHub.Services.AnimeStorageLinker.WriteIfChangedAsync(subFile, $"{cleanBase}{sep}category=sub", ct).ConfigureAwait(false);
        if (File.Exists(single))
        {
            File.Delete(single);
        }
    }

    internal static string MapSubtitleLanguage(string label)
    {
        var l = label.ToLowerInvariant();
        if (l.Contains("german") || l.Contains("deutsch")) return "deu";
        if (l.Contains("spanish") || l.Contains("español") || l.Contains("espanol")) return "spa";
        if (l.Contains("french") || l.Contains("français") || l.Contains("francais")) return "fra";
        if (l.Contains("arabic") || l.Contains("العربية")) return "ara";
        if (l.Contains("italian") || l.Contains("italiano")) return "ita";
        if (l.Contains("portuguese") || l.Contains("português") || l.Contains("portugues")) return "por";
        if (l.Contains("russian") || l.Contains("русский")) return "rus";
        if (l.Contains("japanese") || l.Contains("nihongo")) return "jpn";
        if (l.Contains("korean")) return "kor";
        if (l.Contains("chinese")) return "zho";
        if (l.Contains("turkish")) return "tur";
        if (l.Contains("polish")) return "pol";
        if (l.Contains("dutch")) return "nld";
        if (l.Contains("indonesian")) return "ind";
        if (l.Contains("vietnamese")) return "vie";
        if (l.Contains("thai")) return "tha";
        if (l.Contains("english")) return "eng";
        return "und";
    }

    private static string CleanDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return Regex.Replace(raw, "<[^>]+>", string.Empty)
            .Replace("(Source: AniList)", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private static async Task<JsonElement?> QueryBestAniListMediaAsync(
        HttpClient httpClient,
        string search,
        int? preferredYear,
        bool expectMovie,
        CancellationToken cancellationToken)
    {
        using var alCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        alCts.CancelAfter(TimeSpan.FromSeconds(15));
        using var reqContent = new StringContent(
            JsonSerializer.Serialize(new { query = AniListQuery, variables = new { search } }),
            Encoding.UTF8,
            "application/json");
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://graphql.anilist.co")
        {
            Content = reqContent
        };
        req.Headers.TryAddWithoutValidation("User-Agent", "AnimeKai-Jellyfin/1.0");

        using var alResp = await httpClient.SendAsync(req, alCts.Token).ConfigureAwait(false);
        if (!alResp.IsSuccessStatusCode)
        {
            return null;
        }

        using var alDoc = JsonDocument.Parse(await alResp.Content.ReadAsStringAsync(alCts.Token).ConfigureAwait(false));
        if (!alDoc.RootElement.TryGetProperty("data", out var dataEl) ||
            !dataEl.TryGetProperty("Page", out var pageEl) ||
            !pageEl.TryGetProperty("media", out var mediaArray) ||
            mediaArray.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return ConsumetEpisodeFallbackEnricher.SelectBestAniListCandidate(mediaArray, search, preferredYear, expectMovie);
    }

    private static async Task<EnrichedSeriesMeta?> TryFetchJikanMovieMetaAsync(
        HttpClient httpClient,
        string searchTitle,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await httpClient.GetAsync($"https://api.jikan.moe/v4/anime?q={Uri.EscapeDataString(searchTitle)}&type=movie&limit=5", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var normSearch = ConsumetLibraryHygieneHelper.NormalizeToken(searchTitle);
            foreach (var item in dataEl.EnumerateArray())
            {
                var titleEng = GetStr(item, "title_english");
                var titleDefault = GetStr(item, "title");
                var title = titleEng ?? titleDefault ?? searchTitle;
                var normCand = ConsumetLibraryHygieneHelper.NormalizeToken(titleEng ?? titleDefault ?? string.Empty);
                var normAlt = ConsumetLibraryHygieneHelper.NormalizeToken(titleDefault ?? string.Empty);
                if (normSearch.Length >= 4 &&
                    !normCand.Contains(normSearch, StringComparison.Ordinal) &&
                    !normSearch.Contains(normCand, StringComparison.Ordinal) &&
                    !normAlt.Contains(normSearch, StringComparison.Ordinal) &&
                    !normSearch.Contains(normAlt, StringComparison.Ordinal))
                {
                    continue;
                }

                var plot = CleanDescription(GetStr(item, "synopsis"));
                string? posterUrl = null;
                if (item.TryGetProperty("images", out var imgs) &&
                    imgs.TryGetProperty("jpg", out var jpg))
                {
                    posterUrl = GetStr(jpg, "large_image_url") ?? GetStr(jpg, "image_url");
                }

                int? year = item.TryGetProperty("year", out var yEl) && yEl.TryGetInt32(out var yv) && yv > 1900 ? yv : null;
                double? score = item.TryGetProperty("score", out var sEl) && sEl.TryGetDouble(out var sc) && sc > 0 ? Math.Round(sc, 1) : null;
                if (!string.IsNullOrWhiteSpace(posterUrl) || !string.IsNullOrWhiteSpace(plot))
                {
                    return new EnrichedSeriesMeta(
                        title,
                        GetStr(item, "title_japanese"),
                        plot,
                        null,
                        score,
                        Array.Empty<string>(),
                        posterUrl,
                        null,
                        null,
                        null,
                        null,
                        new Dictionary<int, EnrichedEpisodeMeta>(),
                        IsMovie: true,
                        Format: "MOVIE",
                        Year: year);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Jikan movie fallback failed for {Title}", searchTitle);
        }

        return null;
    }

    private static string? GetStr(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static string? GetIntOrStr(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
        {
            return null;
        }

        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString(),
            JsonValueKind.Number => val.GetRawText(),
            _ => null
        };
    }
}
