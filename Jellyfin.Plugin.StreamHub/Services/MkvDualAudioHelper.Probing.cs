using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

internal static partial class MkvDualAudioHelper
{
    internal static (double VideoSeconds, double FormatSeconds, IReadOnlyList<double> AudioSeconds) ParseFfprobeDurationsWithAudio(string ffprobeOutput)
    {
        double videoSeconds = 0;
        double formatSeconds = 0;
        var audioDurations = new List<double>();
        double currentAudioSeconds = 0;
        var inStream = false;
        var inFormat = false;
        var inVideoStream = false;
        var inAudioStream = false;

        foreach (var raw in ffprobeOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line == "[STREAM]")
            {
                inStream = true;
                inFormat = false;
                inVideoStream = false;
                inAudioStream = false;
                currentAudioSeconds = 0;
                continue;
            }

            if (line == "[/STREAM]")
            {
                if (inAudioStream && currentAudioSeconds > 0)
                {
                    audioDurations.Add(currentAudioSeconds);
                }

                inStream = false;
                inVideoStream = false;
                inAudioStream = false;
                currentAudioSeconds = 0;
                continue;
            }

            if (line == "[FORMAT]")
            {
                inFormat = true;
                inStream = false;
                inVideoStream = false;
                inAudioStream = false;
                continue;
            }

            if (line == "[/FORMAT]")
            {
                inFormat = false;
                continue;
            }

            if (inStream && line.StartsWith("codec_type=", StringComparison.OrdinalIgnoreCase))
            {
                var codecType = line["codec_type=".Length..].Trim();
                inVideoStream = string.Equals(codecType, "video", StringComparison.OrdinalIgnoreCase);
                inAudioStream = string.Equals(codecType, "audio", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if ((inVideoStream || inAudioStream) && line.StartsWith("TAG:DURATION=", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDurationTag(line["TAG:DURATION=".Length..].Trim(), out var sec))
                {
                    if (inVideoStream)
                    {
                        videoSeconds = Math.Max(videoSeconds, sec);
                    }
                    else
                    {
                        currentAudioSeconds = Math.Max(currentAudioSeconds, sec);
                    }
                }

                continue;
            }

            if (line.StartsWith("duration=", StringComparison.OrdinalIgnoreCase))
            {
                var val = line["duration=".Length..].Trim();
                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) && sec > 0)
                {
                    if (inFormat)
                    {
                        formatSeconds = Math.Max(formatSeconds, sec);
                    }
                    else if (inVideoStream)
                    {
                        videoSeconds = Math.Max(videoSeconds, sec);
                    }
                    else if (inAudioStream)
                    {
                        currentAudioSeconds = Math.Max(currentAudioSeconds, sec);
                    }
                }
            }
        }

        if (inAudioStream && currentAudioSeconds > 0)
        {
            audioDurations.Add(currentAudioSeconds);
        }

        return (videoSeconds, formatSeconds, audioDurations);
    }

    internal static bool HasAudioVideoDurationSkew(double videoSeconds, IReadOnlyList<double> audioSecondsList, out double skewedAudioSeconds)
    {
        skewedAudioSeconds = 0;
        if (videoSeconds <= 60 || audioSecondsList.Count == 0)
        {
            return false;
        }

        foreach (var audioSec in audioSecondsList)
        {
            // Allow up to 2.5s trailing AAC/HLS audio padding difference without rejecting valid streams;
            // real intro/desync mismatches exceed 3s.
            if (audioSec > 10 && Math.Abs(audioSec - videoSeconds) > 2.5)
            {
                skewedAudioSeconds = audioSec;
                return true;
            }
        }

        return false;
    }

    private static bool TryParseDurationTag(string value, out double seconds)
    {
        seconds = 0;
        var parts = value.Split(':');
        if (parts.Length != 3)
        {
            return false;
        }

        if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
        {
            seconds = (hours * 3600) + (minutes * 60) + secs;
            return seconds > 0;
        }

        return false;
    }

    internal static async Task<List<ConsumetSubtitle>> VerifySubtitlesParallelAsync(
        HttpClient http,
        IReadOnlyList<ConsumetSubtitle> candidates,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return new List<ConsumetSubtitle>();
        }

        var tasks = candidates.Select(async sub =>
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                using var resp = await http.GetAsync(sub.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                return resp.IsSuccessStatusCode ? sub : null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { return null; }
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(s => s != null).Select(s => s!).ToList();
    }

    internal static async Task<(int BestVideoIdx, List<(string LangCode, string Title)> AudioTracks)> ResolveMasterPlaylistInfoAsync(HttpClient http, string masterM3u8Url, CancellationToken cancellationToken)
    {
        var audioTracks = new List<(string LangCode, string Title)>();
        try
        {
            var text = await http.GetStringAsync(masterM3u8Url, cancellationToken).ConfigureAwait(false);
            var variantIdx = 0;
            var bestIdx = 0;
            long bestBw = -1;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO", StringComparison.OrdinalIgnoreCase))
                {
                    var langM = System.Text.RegularExpressions.Regex.Match(line, @"LANGUAGE=""([^""]+)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    var nameM = System.Text.RegularExpressions.Regex.Match(line, @"NAME=""([^""]+)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    var rawLang = langM.Success ? langM.Groups[1].Value.Trim() : string.Empty;
                    var title = nameM.Success ? nameM.Groups[1].Value.Trim() : (string.IsNullOrWhiteSpace(rawLang) ? $"Audio {audioTracks.Count + 1}" : rawLang);
                    audioTracks.Add((MapHlsAudioLanguage(rawLang, title), title));
                    continue;
                }

                if (!line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var m = System.Text.RegularExpressions.Regex.Match(line, @"BANDWIDTH=(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var bw = m.Success && long.TryParse(m.Groups[1].Value, out var val) ? val : 0;
                if (bw >= bestBw)
                {
                    bestBw = bw;
                    bestIdx = variantIdx;
                }

                variantIdx++;
            }

            return (bestIdx, audioTracks);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return (0, audioTracks);
        }
    }

    /// <summary>
    /// Probes the first video segment and, if present, the first audio track segment of an HLS playlist in parallel
    /// so rate-limited (429/502) CDNs are rejected within 5s instead of stalling ffmpeg.
    /// </summary>
    internal static async Task<bool> ProbeHlsSegmentHealthyAsync(HttpClient http, string masterOrVariantUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var body = await http.GetStringAsync(masterOrVariantUrl, cts.Token).ConfigureAwait(false);
            var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var firstRef = lines.FirstOrDefault(l => !l.StartsWith('#'));
            if (string.IsNullOrWhiteSpace(firstRef))
            {
                return false;
            }

            var probeTasks = new List<Task<bool>>
            {
                ProbeSinglePlaylistFirstSegmentAsync(http, masterOrVariantUrl, firstRef, cts.Token)
            };

            var firstAudioLine = lines.FirstOrDefault(l => l.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(firstAudioLine))
            {
                var uriMatch = System.Text.RegularExpressions.Regex.Match(firstAudioLine, @"URI=""([^""]+)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (uriMatch.Success && !string.IsNullOrWhiteSpace(uriMatch.Groups[1].Value))
                {
                    probeTasks.Add(ProbeSinglePlaylistFirstSegmentAsync(http, masterOrVariantUrl, uriMatch.Groups[1].Value, cts.Token));
                }
            }

            var results = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            return results.All(ok => ok);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task<bool> ProbeSinglePlaylistFirstSegmentAsync(HttpClient http, string baseUrl, string relativeOrAbsoluteRef, CancellationToken cancellationToken)
    {
        var nextUrl = Uri.TryCreate(relativeOrAbsoluteRef, UriKind.Absolute, out var abs)
            ? abs.ToString()
            : new Uri(new Uri(baseUrl), relativeOrAbsoluteRef).ToString();

        if (nextUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            var variantBody = await http.GetStringAsync(nextUrl, cancellationToken).ConfigureAwait(false);
            var segRef = variantBody.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault(l => !l.StartsWith('#'));
            if (string.IsNullOrWhiteSpace(segRef))
            {
                return false;
            }

            nextUrl = Uri.TryCreate(segRef, UriKind.Absolute, out var segAbs)
                ? segAbs.ToString()
                : new Uri(new Uri(nextUrl), segRef).ToString();
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, nextUrl);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    internal static List<int> BuildOrderedAudioIndices(IReadOnlyList<(string LangCode, string Title)> audioTracks, string preferredCategory)
    {
        var isDubPreferred = string.Equals(preferredCategory, "dub", StringComparison.OrdinalIgnoreCase);
        var targetLang = isDubPreferred ? "eng" : "jpn";
        var prefIdx = 0;
        for (var i = 0; i < audioTracks.Count; i++)
        {
            if (string.Equals(audioTracks[i].LangCode, targetLang, StringComparison.OrdinalIgnoreCase))
            {
                prefIdx = i;
                break;
            }
        }

        var ordered = new List<int> { prefIdx };
        var preferredOrder = isDubPreferred
            ? new[] { "eng", "deu", "jpn", "zho" }
            : new[] { "jpn", "eng", "deu", "zho" };
        foreach (var lang in preferredOrder)
        {
            for (var i = 0; i < audioTracks.Count; i++)
            {
                if (!ordered.Contains(i) && string.Equals(audioTracks[i].LangCode, lang, StringComparison.OrdinalIgnoreCase))
                {
                    ordered.Add(i);
                }
            }
        }

        for (var i = 0; i < audioTracks.Count && ordered.Count < 4; i++)
        {
            if (!ordered.Contains(i))
            {
                ordered.Add(i);
            }
        }

        return ordered;
    }
}
