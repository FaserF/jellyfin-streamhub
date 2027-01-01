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

/// <summary>
/// Helper for dual-audio (Sub + Dub) stream resolution and cache pruning in <see cref="MkvRemuxHelper"/>.
/// </summary>
internal static partial class MkvDualAudioHelper
{
    internal static async Task<(string? AltAudioUrl, List<ConsumetSubtitle> ExtraSubs)> ResolveAltAudioAsync(
        HttpClient http,
        string baseUrl,
        string provider,
        string episodeId,
        string primaryCategory,
        CancellationToken cancellationToken)
    {
        var altCat = string.Equals(primaryCategory, "dub", StringComparison.OrdinalIgnoreCase) ? "sub" : "dub";
        var altWatchUrl = $"{baseUrl}/anime/{Uri.EscapeDataString(provider)}/watch/{Uri.EscapeDataString(episodeId)}?category={altCat}";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await ConsumetProxyAuthHelper.SendAuthenticatedGetAsync(
                http,
                altWatchUrl,
                HttpCompletionOption.ResponseContentRead,
                cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (null, new List<ConsumetSubtitle>());
            }

            var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var watch = JsonSerializer.Deserialize<ConsumetWatchResponse>(json);
            var extraSubs = watch?.Subtitles?.Where(s => !string.IsNullOrWhiteSpace(s.Url)).ToList() ?? new List<ConsumetSubtitle>();
            if (string.Equals(altCat, "dub", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(watch?.DubUrl))
            {
                return (null, extraSubs);
            }

            var altUrl = watch?.Sources?.FirstOrDefault(s => s.IsM3U8)?.Url ?? watch?.Sources?.FirstOrDefault()?.Url;
            return (altUrl, extraSubs);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, new List<ConsumetSubtitle>());
        }
        catch (HttpRequestException)
        {
            return (null, new List<ConsumetSubtitle>());
        }
        catch (JsonException)
        {
            return (null, new List<ConsumetSubtitle>());
        }
    }

    internal static string MapHlsAudioLanguage(string rawLang, string title)
    {
        var l = rawLang.ToLowerInvariant();
        if (l is "en" or "eng") return "eng";
        if (l is "ja" or "jpn") return "jpn";
        if (l is "de" or "deu" or "ger") return "deu";
        if (l is "es" or "spa") return "spa";
        if (l is "fr" or "fra" or "fre") return "fra";
        if (l is "it" or "ita") return "ita";
        if (l is "pt" or "por") return "por";
        if (l is "ru" or "rus") return "rus";
        if (l is "ko" or "kor") return "kor";
        if (l is "zh" or "zho" or "chi") return "zho";
        return ConsumetMetadataEnricher.MapSubtitleLanguage(title);
    }

    internal const int DefaultMaxCacheFiles = 10;
    internal const long DefaultMaxCacheBytes = 4L * 1024 * 1024 * 1024;
    internal static long ResolveMaxCacheBytes()
    {
        var raw = Environment.GetEnvironmentVariable("STREAMHUB_CACHE_MAX_BYTES");
        if (!string.IsNullOrWhiteSpace(raw) && long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 256L * 1024 * 1024)
        {
            return parsed;
        }

        return DefaultMaxCacheBytes;
    }
    internal static readonly SemaphoreSlim GlobalActiveRemuxGate = new(3, 3);
    internal static readonly SemaphoreSlim GlobalPrefetchGate = new(1, 1);
    private static int _activeForegroundRemuxes;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ActivePartPaths = new(StringComparer.OrdinalIgnoreCase);

    internal static int ActiveForegroundRemuxCount => Volatile.Read(ref _activeForegroundRemuxes);

    internal static void EnterForegroundRemux() => Interlocked.Increment(ref _activeForegroundRemuxes);

    internal static void ExitForegroundRemux()
    {
        if (Interlocked.Decrement(ref _activeForegroundRemuxes) < 0)
        {
            Volatile.Write(ref _activeForegroundRemuxes, 0);
        }
    }

    internal static bool HasMatroskaEbmlHeader(string filePath)
    {
        try
        {
            Span<byte> header = stackalloc byte[4];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Read(header) < 4)
            {
                return false;
            }

            return header[0] == 0x1A && header[1] == 0x45 && header[2] == 0xDF && header[3] == 0xA3;
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal static void RegisterActivePart(string partPath)
    {
        if (!string.IsNullOrWhiteSpace(partPath))
        {
            ActivePartPaths[Path.GetFullPath(partPath)] = 1;
        }
    }

    internal static void UnregisterActivePart(string partPath)
    {
        if (!string.IsNullOrWhiteSpace(partPath))
        {
            ActivePartPaths.TryRemove(Path.GetFullPath(partPath), out _);
        }
    }

    internal static bool IsPartActive(string partPath) =>
        !string.IsNullOrWhiteSpace(partPath) && ActivePartPaths.ContainsKey(Path.GetFullPath(partPath));

    internal static void PruneCache(string cacheDir, int maxFiles, long maxBytes = DefaultMaxCacheBytes)
    {
        if (!Directory.Exists(cacheDir))
        {
            return;
        }

        var dirInfo = new DirectoryInfo(cacheDir);
        foreach (var stalePart in dirInfo.GetFiles("*.part"))
        {
            if (IsPartActive(stalePart.FullName))
            {
                continue;
            }

            if (stalePart.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-15))
            {
                try { stalePart.Delete(); } catch (IOException) { /* busy */ }
            }
        }

        var files = dirInfo
            .GetFiles("*.mkv")
            .OrderByDescending(f => f.LastAccessTimeUtc)
            .ToList();

        var keptCount = 0;
        var keptBytes = 0L;
        foreach (var file in files)
        {
            var len = file.Length;
            if (keptCount < Math.Max(1, maxFiles) && (maxBytes <= 0 || keptBytes + len <= maxBytes))
            {
                keptCount++;
                keptBytes += len;
                continue;
            }

            try { file.Delete(); } catch (IOException) { /* busy */ }
        }
    }

    internal static void Touch(string path)
    {
        try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch (IOException) { /* ignore */ }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Provider, string EpisodeId, string? YtDubId)> NextEpisodeMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> PrefetchCooldowns = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long LastWriteTicks, double? DurationSeconds)> ValidatedMkvCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void MarkValidated(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            var fi = new FileInfo(filePath);
            if (fi.Exists && fi.Length > 0)
            {
                ValidatedMkvCache[filePath] = (fi.Length, fi.LastWriteTimeUtc.Ticks, null);
            }
        }
        catch (IOException)
        {
            // File vanished before caching metadata; next read will validate normally.
        }
    }

    internal static void InvalidateValidation(string filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            ValidatedMkvCache.TryRemove(filePath, out _);
        }
    }

    internal static void RegisterNextEpisode(string provider, string episodeId, string nextProvider, string nextEpisodeId, string? nextYtDubId = null)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(episodeId) ||
            string.IsNullOrWhiteSpace(nextProvider) || string.IsNullOrWhiteSpace(nextEpisodeId))
        {
            return;
        }

        NextEpisodeMap[$"{provider}:{episodeId}"] = (nextProvider, nextEpisodeId, nextYtDubId);
    }

    internal static void ClearPrefetchCooldown(string provider, string episodeId)
    {
        foreach (var key in PrefetchCooldowns.Keys.Where(k => k.StartsWith($"{provider}:{episodeId}:", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            PrefetchCooldowns.TryRemove(key, out _);
        }
    }

    internal static void ScheduleNextEpisodePrefetch(
        string consumetUrl,
        string provider,
        string episodeId,
        string category,
        string ytBaseUrl,
        Microsoft.Extensions.Logging.ILogger logger,
        ConsumetDynamicDirectResolver? dynamicResolver = null)
    {
        if (!NextEpisodeMap.TryGetValue($"{provider}:{episodeId}", out var next))
        {
            return;
        }

        var cacheKey = $"{next.Provider}:{next.EpisodeId}:{category}:{next.YtDubId ?? string.Empty}";
        var nextCachePath = MkvRemuxHelper.GetConsumetCachePath(next.Provider, next.EpisodeId, category, next.YtDubId);
        if (File.Exists(nextCachePath))
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (PrefetchCooldowns.TryGetValue(cacheKey, out var until) && now < until)
        {
            return;
        }

        if (ActiveForegroundRemuxCount > 0)
        {
            logger.LogDebug("Deferring prefetch for {Provider}/{EpisodeId}: {Count} foreground remux(es) active.", next.Provider, next.EpisodeId, ActiveForegroundRemuxCount);
            return;
        }

        var ytAudioUrl = !string.IsNullOrWhiteSpace(next.YtDubId)
            ? $"{ytBaseUrl.Trim().TrimEnd('/')}/api/youtubePlugin/stream/{Uri.EscapeDataString(next.YtDubId)}/audio.m4a"
            : null;

        _ = Task.Run(async () =>
        {
            if (ActiveForegroundRemuxCount > 0)
            {
                logger.LogDebug("Deferring prefetch for {Provider}/{EpisodeId}: foreground remux started before gate acquisition.", next.Provider, next.EpisodeId);
                return;
            }

            if (!await GlobalPrefetchGate.WaitAsync(0).ConfigureAwait(false))
            {
                logger.LogDebug("Skipping prefetch for {Provider}/{EpisodeId}: another prefetch is already running.", next.Provider, next.EpisodeId);
                return;
            }

            PrefetchCooldowns[cacheKey] = DateTime.UtcNow.AddMinutes(15);
            try
            {
                if (MkvRemuxHelper.IsInConsumetNegativeCache(next.Provider, next.EpisodeId, category))
                {
                    logger.LogDebug("Skipping prefetch for {Provider}/{EpisodeId}: in 5-min negative cache.", next.Provider, next.EpisodeId);
                    PrefetchCooldowns[cacheKey] = DateTime.UtcNow.AddMinutes(2);
                    return;
                }

                logger.LogInformation("Prefetching next episode {Provider}/{EpisodeId} (cat={Cat}, ytDub={Yt})", next.Provider, next.EpisodeId, category, next.YtDubId ?? "none");
                var cached = await MkvRemuxHelper.EnsureConsumetMkvAsync(consumetUrl, next.Provider, next.EpisodeId, category, logger, CancellationToken.None, next.YtDubId, ytAudioUrl, dynamicResolver, isPrefetch: true).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(cached))
                {
                    PrefetchCooldowns[cacheKey] = DateTime.UtcNow.AddMinutes(2);
                }
            }
            catch (Exception ex)
            {
                PrefetchCooldowns[cacheKey] = DateTime.UtcNow.AddMinutes(2);
                logger.LogDebug(ex, "Next-episode prefetch failed for {Provider}/{EpisodeId}", next.Provider, next.EpisodeId);
            }
            finally
            {
                GlobalPrefetchGate.Release();
            }
        });
    }

    internal static async Task<bool> ValidateMkvVideoDurationAsync(
        string filePath,
        int? expectedDurationSeconds,
        ILogger logger,
        CancellationToken cancellationToken,
        double? minDurationSeconds = null)
    {
        var fi = new FileInfo(filePath);
        if (!fi.Exists || fi.Length <= 0)
        {
            ValidatedMkvCache.TryRemove(filePath, out _);
            return false;
        }

        if (expectedDurationSeconds == null &&
            ValidatedMkvCache.TryGetValue(filePath, out var cached) &&
            cached.Length == fi.Length &&
            cached.LastWriteTicks == fi.LastWriteTimeUtc.Ticks &&
            (minDurationSeconds is null or <= 0 || cached.DurationSeconds.HasValue))
        {
            if (minDurationSeconds is > 0 && cached.DurationSeconds is > 0 && cached.DurationSeconds.Value < minDurationSeconds.Value)
            {
                logger.LogWarning("MKV validation rejected cached {Path}: video {Video:F1}s < minimum {Min:F0}s", filePath, cached.DurationSeconds.Value, minDurationSeconds.Value);
                return false;
            }

            return true;
        }

        var ffprobePath = File.Exists("/usr/lib/jellyfin-ffmpeg/ffprobe") ? "/usr/lib/jellyfin-ffmpeg/ffprobe" : "ffprobe";
        var psi = new ProcessStartInfo
        {
            FileName = ffprobePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-show_entries");
        psi.ArgumentList.Add("format=duration:stream=codec_type,duration:stream_tags=DURATION");
        psi.ArgumentList.Add("-of");
        psi.ArgumentList.Add("default=noprint_wrappers=0");
        psi.ArgumentList.Add(filePath);

        try
        {
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                ValidatedMkvCache[filePath] = (fi.Length, fi.LastWriteTimeUtc.Ticks, null);
                return true;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            var stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                logger.LogWarning("MKV validation ffprobe failed ({Code}) for {Path}", proc.ExitCode, filePath);
                return false;
            }

            var (videoSeconds, formatSeconds, audioSecondsList) = ParseFfprobeDurationsWithAudio(stdout);
            if (videoSeconds <= 0)
            {
                logger.LogWarning("MKV validation rejected {Path}: missing or zero video duration", filePath);
                return false;
            }

            if (minDurationSeconds is > 0 && videoSeconds < minDurationSeconds.Value)
            {
                logger.LogWarning("MKV validation rejected {Path}: video {Video:F1}s < minimum {Min:F0}s (short/decoy clip)", filePath, videoSeconds, minDurationSeconds.Value);
                return false;
            }

            if (expectedDurationSeconds is > 60 && videoSeconds < expectedDurationSeconds.Value * 0.90)
            {
                logger.LogWarning("MKV validation rejected {Path}: video {Video:F1}s < 90% of expected {Expected}s", filePath, videoSeconds, expectedDurationSeconds.Value);
                return false;
            }

            if (formatSeconds > 60 && videoSeconds < formatSeconds * 0.90)
            {
                logger.LogWarning("MKV validation rejected {Path}: video {Video:F1}s < 90% of container {Format:F1}s", filePath, videoSeconds, formatSeconds);
                return false;
            }

            if (HasAudioVideoDurationSkew(videoSeconds, audioSecondsList, out var skewedAudio))
            {
                logger.LogWarning("MKV validation rejected {Path}: audio duration {Audio:F1}s differs from video {Video:F1}s (intro/desync mismatch)", filePath, skewedAudio, videoSeconds);
                return false;
            }

            ValidatedMkvCache[filePath] = (fi.Length, fi.LastWriteTimeUtc.Ticks, videoSeconds);
            return true;
        }
        catch (Win32Exception)
        {
            ValidatedMkvCache[filePath] = (fi.Length, fi.LastWriteTimeUtc.Ticks, null);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (fi.Length >= 5L * 1024 * 1024 && HasMatroskaEbmlHeader(filePath))
            {
                logger.LogWarning("MKV validation ffprobe timed out after 15s for {Path} ({SizeMb:F1}MB, valid EBML header); trusting cached file.", filePath, fi.Length / (1024.0 * 1024.0));
                ValidatedMkvCache[filePath] = (fi.Length, fi.LastWriteTimeUtc.Ticks, null);
                return true;
            }

            logger.LogWarning("MKV validation ffprobe timed out for {Path}", filePath);
            return false;
        }
    }

    internal static (double VideoSeconds, double FormatSeconds) ParseFfprobeDurations(string ffprobeOutput)
    {
        var (videoSeconds, formatSeconds, _) = ParseFfprobeDurationsWithAudio(ffprobeOutput);
        return (videoSeconds, formatSeconds);
    }

}
