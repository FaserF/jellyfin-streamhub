using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class MkvRemuxHelper
{
    private static readonly ConcurrentDictionary<string, SocketsHttpHandler> SharedHandlers = new(StringComparer.Ordinal);

    internal static HttpClient CreateHttpClient(IReadOnlyDictionary<string, string>? headers, string? proxyUrl = null)
    {
        var key = string.IsNullOrWhiteSpace(proxyUrl) ? "__direct__" : proxyUrl.Trim();
        var handler = SharedHandlers.GetOrAdd(key, k =>
        {
            var h = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
            if (k != "__direct__")
            {
                h.Proxy = new System.Net.WebProxy(k);
                h.UseProxy = true;
            }
            return h;
        });
        var http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(25) };
        var hasCustomUa = headers is not null && headers.Keys.Any(k => string.Equals(k, "User-Agent", StringComparison.OrdinalIgnoreCase));
        if (!hasCustomUa)
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        }

        if (headers is not null)
        {
            foreach (var pair in headers)
            {
                http.DefaultRequestHeaders.TryAddWithoutValidation(pair.Key, pair.Value);
            }
        }

        return http;
    }

    internal static ProcessStartInfo BuildFfmpegProcessStartInfo(
        string streamUrl,
        string? altAudioUrl,
        string category,
        IReadOnlyList<ConsumetSubtitle> subs,
        int bestVideoIdx,
        IReadOnlyList<(string LangCode, string Title)> audioTracks,
        string outputTarget,
        bool isPipe = false,
        bool isYtDub = false,
        IReadOnlyDictionary<string, string>? headers = null,
        string? proxyUrl = null,
        int altBestVideoIdx = 0)
    {
        var ffmpegPath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg") ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : "ffmpeg";
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ApplyProxyEnvironment(psi, proxyUrl);

        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-fflags");
        psi.ArgumentList.Add("+genpts+discardcorrupt");
        psi.ArgumentList.Add("-err_detect");
        psi.ArgumentList.Add("ignore_err");
        psi.ArgumentList.Add("-avoid_negative_ts");
        psi.ArgumentList.Add("make_zero");
        psi.ArgumentList.Add("-start_at_zero");
        psi.ArgumentList.Add("-analyzeduration");
        psi.ArgumentList.Add(isPipe ? "1500000" : "5000000");
        psi.ArgumentList.Add("-probesize");
        psi.ArgumentList.Add(isPipe ? "1500000" : "5000000");
        psi.ArgumentList.Add("-allowed_extensions");
        psi.ArgumentList.Add("ALL");
        AddHttpHeaders(psi, headers);
        var primaryOpts = streamUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
            ? new[] { "-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_on_network_error", "1", "-reconnect_on_http_error", "429,500,502,503,504", "-reconnect_delay_max", "5", "-rw_timeout", "20000000", "-m3u8_hold_counters", "5", "-i", streamUrl }
            : new[] { "-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_on_network_error", "1", "-reconnect_on_http_error", "429,500,502,503,504", "-reconnect_delay_max", "5", "-rw_timeout", "20000000", "-i", streamUrl };
        foreach (var opt in primaryOpts)
        {
            psi.ArgumentList.Add(opt);
        }
        var effectiveAltAudioUrl = (isPipe && !isYtDub) ? null : altAudioUrl;
        var hasAltAudio = !string.IsNullOrWhiteSpace(effectiveAltAudioUrl);
        if (hasAltAudio)
        {
            AddHttpHeaders(psi, headers);
            foreach (var opt in new[] { "-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_on_network_error", "1", "-reconnect_on_http_error", "429,500,502,503,504", "-reconnect_delay_max", "2", "-rw_timeout", "15000000", "-i", effectiveAltAudioUrl! })
            {
                psi.ArgumentList.Add(opt);
            }
        }

        foreach (var sub in subs)
        {
            AddHttpHeaders(psi, headers);
            psi.ArgumentList.Add("-rw_timeout");
            psi.ArgumentList.Add("8000000");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(sub.Url);
        }

        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add($"0:v:{bestVideoIdx}");
        var isDubOnly = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase);
        List<int>? orderedAudio = null;
        if (audioTracks.Count > 1)
        {
            orderedAudio = MkvDualAudioHelper.BuildOrderedAudioIndices(audioTracks, category);
            if (isPipe && !isYtDub && orderedAudio.Count > 1)
            {
                orderedAudio = orderedAudio.Take(1).ToList();
            }

            foreach (var srcIdx in orderedAudio)
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(bestVideoIdx > 0 ? $"0:p:{bestVideoIdx}:a:{srcIdx}?" : $"0:a:{srcIdx}?");
            }
        }
        else
        {
            var ytFirst = isYtDub && hasAltAudio;
            if (ytFirst)
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(altBestVideoIdx > 0 ? $"1:p:{altBestVideoIdx}:a:0?" : "1:a:0?");
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(bestVideoIdx > 0 ? $"0:p:{bestVideoIdx}:a:0?" : "0:a:0?");
            }
            else
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(bestVideoIdx > 0 ? $"0:p:{bestVideoIdx}:a:0?" : "0:a:0?");
                if (hasAltAudio)
                {
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add(altBestVideoIdx > 0 ? $"1:p:{altBestVideoIdx}:a:0?" : "1:a:0?");
                }
            }
        }
        var subInputOffset = hasAltAudio ? 2 : 1;
        for (var i = 0; i < subs.Count; i++)
        {
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add($"{i + subInputOffset}:s:0?");
        }

        psi.ArgumentList.Add("-c:v");
        psi.ArgumentList.Add("copy");
        if (isYtDub && hasAltAudio)
        {
            psi.ArgumentList.Add("-c:a:0");
            psi.ArgumentList.Add("aac");
            psi.ArgumentList.Add("-b:a:0");
            psi.ArgumentList.Add("192k");
            psi.ArgumentList.Add("-filter:a:0");
            psi.ArgumentList.Add("dynaudnorm=f=150:g=15:p=0.95");
            psi.ArgumentList.Add("-c:a:1");
            if (isPipe)
            {
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a:1");
                psi.ArgumentList.Add("192k");
            }
            else
            {
                psi.ArgumentList.Add("copy");
            }
        }
        else
        {
            psi.ArgumentList.Add("-c:a");
            if (isPipe)
            {
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a");
                psi.ArgumentList.Add("192k");
            }
            else
            {
                psi.ArgumentList.Add("copy");
            }
        }
        psi.ArgumentList.Add("-c:s");
        psi.ArgumentList.Add("srt");
        if (orderedAudio != null)
        {
            for (var outIdx = 0; outIdx < orderedAudio.Count; outIdx++)
            {
                var track = audioTracks[orderedAudio[outIdx]];
                psi.ArgumentList.Add($"-metadata:s:a:{outIdx}");
                psi.ArgumentList.Add($"language={track.LangCode}");
                psi.ArgumentList.Add($"-metadata:s:a:{outIdx}");
                psi.ArgumentList.Add($"title={track.Title}");
                psi.ArgumentList.Add($"-disposition:a:{outIdx}");
                psi.ArgumentList.Add(outIdx == 0 ? "default" : "0");
            }
        }
        else
        {
            var ytDefault = isYtDub && hasAltAudio;
            psi.ArgumentList.Add("-metadata:s:a:0");
            psi.ArgumentList.Add(isDubOnly || ytDefault ? "language=eng" : "language=jpn");
            psi.ArgumentList.Add("-metadata:s:a:0");
            psi.ArgumentList.Add(ytDefault ? "title=English (YouTube Fan-Dub)" : (isDubOnly ? "title=English (Dub)" : "title=Japanese"));
            psi.ArgumentList.Add("-disposition:a:0");
            psi.ArgumentList.Add("default");
            if (hasAltAudio)
            {
                psi.ArgumentList.Add("-metadata:s:a:1");
                psi.ArgumentList.Add(isDubOnly || ytDefault ? "language=jpn" : "language=eng");
                psi.ArgumentList.Add("-metadata:s:a:1");
                psi.ArgumentList.Add(ytDefault ? "title=Original" : (isDubOnly ? "title=Japanese" : "title=English (Dub)"));
                psi.ArgumentList.Add("-disposition:a:1");
                psi.ArgumentList.Add("0");
            }
        }

        for (var i = 0; i < subs.Count; i++)
        {
            var label = string.IsNullOrWhiteSpace(subs[i].Lang) ? $"Subtitle {i + 1}" : subs[i].Lang!.Trim();
            var langCode = ConsumetMetadataEnricher.MapSubtitleLanguage(label);
            psi.ArgumentList.Add($"-metadata:s:s:{i}");
            psi.ArgumentList.Add($"language={langCode}");
            psi.ArgumentList.Add($"-metadata:s:s:{i}");
            psi.ArgumentList.Add($"title={label}");
            psi.ArgumentList.Add($"-disposition:s:{i}");
            psi.ArgumentList.Add("0");
        }

        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("matroska");
        psi.ArgumentList.Add(outputTarget);
        return psi;
    }

    internal static void AddHttpHeaders(ProcessStartInfo psi, IReadOnlyDictionary<string, string>? headers)
    {
        var ua = headers?
            .FirstOrDefault(pair => string.Equals(pair.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
            .Value;
        psi.ArgumentList.Add("-user_agent");
        psi.ArgumentList.Add(!string.IsNullOrWhiteSpace(ua)
            ? ua!
            : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");

        if (headers is null || headers.Count == 0)
        {
            return;
        }

        var lines = headers
            .Where(pair => !string.Equals(pair.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Key)
                && !string.IsNullOrWhiteSpace(pair.Value))
            .Select(pair => $"{pair.Key}: {pair.Value}")
            .ToArray();
        if (lines.Length > 0)
        {
            psi.ArgumentList.Add("-headers");
            psi.ArgumentList.Add(string.Join("\r\n", lines) + "\r\n");
        }
    }

    private static readonly ConcurrentDictionary<string, DateTimeOffset> BlockedSubtitleHosts = new(StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<ConsumetSubtitle> FilterBlockedSubtitles(IReadOnlyList<ConsumetSubtitle> subs)
    {
        if (subs.Count == 0 || BlockedSubtitleHosts.IsEmpty)
        {
            return subs;
        }

        var now = DateTimeOffset.UtcNow;
        var filtered = new List<ConsumetSubtitle>(subs.Count);
        foreach (var sub in subs)
        {
            if (Uri.TryCreate(sub.Url, UriKind.Absolute, out var uri) &&
                BlockedSubtitleHosts.TryGetValue(uri.Host, out var until) &&
                until > now)
            {
                continue;
            }

            filtered.Add(sub);
        }

        return filtered;
    }

    internal static void MarkBlockedSubtitleHosts(IReadOnlyList<ConsumetSubtitle> subs, string stderr)
    {
        if (subs.Count == 0 || string.IsNullOrWhiteSpace(stderr))
        {
            return;
        }

        if (!stderr.Contains("403 Forbidden", StringComparison.OrdinalIgnoreCase) &&
            !stderr.Contains("404 Not Found", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var until = DateTimeOffset.UtcNow.AddMinutes(15);
        foreach (var sub in subs)
        {
            if (Uri.TryCreate(sub.Url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                BlockedSubtitleHosts[uri.Host] = until;
            }
        }
    }
}
