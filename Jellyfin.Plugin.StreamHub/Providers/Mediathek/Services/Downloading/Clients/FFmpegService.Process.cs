using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Library;
using Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Metadata;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Providers.Mediathek.Services.Downloading.Clients;

public partial class FFmpegService
{
    /// <inheritdoc />
    public async Task<bool> DownloadFileAsync(string url, string outputPath, int readRate, IProgress<double> progress, CancellationToken cancellationToken, Metadata.MediaMetadata? metadata = null)
    {
        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(url, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogError("URL validation failed for '{Url}'", url);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "URL validation threw exception for '{Url}'", url);
            return false;
        }

        _logger.LogInformation("Downloading media from '{Url}' to '{Output}'", url, outputPath);

        var args = new List<string>();

        // M3U8/HLS streams need protocol whitelist
        if (url.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-protocol_whitelist");
            args.Add("file,http,https,tcp,tls");
        }

        if (readRate > 0)
        {
            args.Add("-readrate");
            args.Add(readRate.ToString(CultureInfo.InvariantCulture));
        }

        args.Add("-i");
        args.Add(url);

        if (metadata is not null)
        {
            var metadataJson = MediaMetadataKeys.Serialize(metadata);
            args.Add("-metadata");
            args.Add($"{MediaMetadataKeys.MetadataKey}={metadataJson}");
        }

        args.Add("-c");
        args.Add("copy");
        args.Add("-f");
        args.Add("matroska");
        args.Add("-y");
        args.Add(outputPath);

        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger.LogError(
                "FFmpeg download failed with exit code {ExitCode}. Error output (last 2000 chars): {Error}",
                res.ExitCode,
                res.Error?.Length > 2000 ? res.Error[^2000..] : res.Error);
        }

        return res.ExitCode == 0;
    }

    /// <inheritdoc />
    public async Task<(int ExitCode, string Output, string Error)> ExecuteFFmpegAsync(IEnumerable<string> args, CancellationToken cancellationToken, bool useProbe = false, IProgress<double>? progress = null)
    {
        string? executablePath = useProbe ? _mediaEncoder.ProbePath : _mediaEncoder.EncoderPath;
        string toolName = useProbe ? "FFprobe" : "FFmpeg";

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            _logger.LogError("{ToolName} path is not configured.", toolName);
            return (-1, string.Empty, $"{toolName} path is not configured.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process();
        process.StartInfo = startInfo;

        var onExitHandler = GetProcessExitHandler(process);

        try
        {
            process.Start();

            AppDomain.CurrentDomain.ProcessExit += onExitHandler;

            using var registration = cancellationToken.Register(() =>
            {
                KillProcess(process);
            });

            if (progress != null)
            {
                var outputBuilder = new StringBuilder();
                var errorBuilder = new StringBuilder();
                TimeSpan totalDuration = TimeSpan.Zero;

                process.OutputDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        outputBuilder.AppendLine(e.Data);
                    }
                };

                process.ErrorDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        errorBuilder.AppendLine(e.Data);
                        var parseResult = ParseLine(e.Data);
                        ParseProgress(parseResult, progress, ref totalDuration);
                    }
                };

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                return (process.ExitCode, outputBuilder.ToString(), errorBuilder.ToString());
            }
            else
            {
                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);

                return (process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("{ToolName} execution cancelled.", toolName);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing {ToolName}.", toolName);
            return (-1, string.Empty, ex.Message);
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= onExitHandler;
            KillProcess(process);
        }
    }

    private void ParseProgress(ParseResult parseResult, IProgress<double> progress, ref TimeSpan totalDuration)
    {
        // Check for duration
        if (totalDuration == TimeSpan.Zero)
        {
            totalDuration = parseResult.TotalDuration;
        }

        // Check for time
        if (totalDuration != TimeSpan.Zero && parseResult.CurrentTime != TimeSpan.Zero)
        {
            var percentage = (parseResult.CurrentTime.TotalSeconds / totalDuration.TotalSeconds) * 100;
            if (percentage > 100)
            {
                percentage = 100;
            }

            progress.Report(percentage);
        }
    }

    private ParseResult ParseLine(string line)
    {
        var parseResult = new ParseResult();

        // Parse Total Duration
        var matchTotal = DurationRegex.Match(line);
        if (matchTotal.Success)
        {
            if (TimeSpan.TryParse(matchTotal.Groups[1].Value, CultureInfo.InvariantCulture, out var duration))
            {
                parseResult.TotalDuration = duration;
            }
        }

        // Parse Current Time
        var matchTime = TimeRegex.Match(line);
        if (matchTime.Success)
        {
            if (TimeSpan.TryParse(matchTime.Groups[1].Value, CultureInfo.InvariantCulture, out var currentTime))
            {
                parseResult.CurrentTime = currentTime;
            }
        }

        // Parse Bitrate
        var matchBitrate = BitrateRegex.Match(line);
        if (matchBitrate.Success)
        {
            parseResult.Bitrate = matchBitrate.Groups[1].Value;
        }

        // Parse Speed
        var matchSpeed = SpeedRegex.Match(line);
        if (matchSpeed.Success)
        {
            parseResult.CurrentSpeed = matchSpeed.Groups[1].Value;
        }

        return parseResult;
    }

    private EventHandler GetProcessExitHandler(Process process)
    {
        return (sender, e) =>
        {
            KillProcess(process);
        };
    }

    private void KillProcess(Process process)
    {
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to kill ffmpeg process.");
        }
    }

    // Helper classes for JSON deserialization of ffprobe output
    private sealed record FfprobeOutput
    {
        [JsonPropertyName("streams")]
        public List<FfprobeStream>? Streams { get; init; } // Verwenden Sie 'init' für Unveränderlichkeit

        [JsonPropertyName("format")]
        public FfprobeFormat? Format { get; init; }
    }

    private sealed record FfprobeStream
    {
        [JsonPropertyName("width")]
        public int? Width { get; init; }

        [JsonPropertyName("height")]
        public int? Height { get; init; }

        [JsonPropertyName("duration")]
        public string? Duration { get; init; } // ffprobe outputs duration as string "HH:MM:SS.MICROSECONDS"

        [JsonPropertyName("codec_type")]
        public string? CodecType { get; init; }
    }

    private sealed record FfprobeFormat
    {
        [JsonPropertyName("duration")]
        public string? Duration { get; init; } // Can also be in format section

        [JsonPropertyName("size")]
        public string? Size { get; init; } // Size as string
    }

    private sealed record ParseResult
    {
        public TimeSpan TotalDuration { get; set; }

        public TimeSpan CurrentTime { get; set; }

        public string? CurrentSpeed { get; set; }

        public string? Bitrate { get; set; }
    }
}
