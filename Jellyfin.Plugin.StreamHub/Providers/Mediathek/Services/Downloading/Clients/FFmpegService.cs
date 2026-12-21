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

/// <summary>
/// Service for handling ffmpeg operations.
/// </summary>
public partial class FFmpegService : IFFmpegService
{
    private readonly ILogger<FFmpegService> _logger;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IUrlValidationService _urlValidationService;

    private static readonly Regex DurationRegex = new Regex(@"Duration:\s+(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex TimeRegex = new Regex(@"time=(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex BitrateRegex = new Regex(@"bitrate=\s*([\d\.]+\s*\w+/s)", RegexOptions.Compiled);
    private static readonly Regex SpeedRegex = new Regex(@"speed=\s*([\d\.]+x)", RegexOptions.Compiled);

    /// <summary>
    /// Initializes a new instance of the <see cref="FFmpegService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="mediaEncoder">The MediaEncoder.</param>
    /// <param name="urlValidationService">The UrlValidationService.</param>
    public FFmpegService(ILogger<FFmpegService> logger, IMediaEncoder mediaEncoder, IUrlValidationService urlValidationService)
    {
        _logger = logger;
        _mediaEncoder = mediaEncoder;
        _urlValidationService = urlValidationService;
    }

    /// <inheritdoc />
    public async Task<bool> ExtractAudioAsync(string tempVideoPath, string outputAudioPath, string languageCode, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Extracting audio from '{Input}' to '{Output}' with language '{Lang}'", tempVideoPath, outputAudioPath, languageCode);
        if (string.IsNullOrWhiteSpace(_mediaEncoder.EncoderPath))
        {
            _logger.LogError("FFmpeg encoder path is not configured.");
            return false;
        }

        // Build ffmpeg arguments
        string[] args = ["-i", tempVideoPath, "-vn", "-acodec", "copy", "-metadata:s:a:0", $"language={languageCode}", "-f", "matroska", "-y", outputAudioPath];
        // Execute ffmpeg
        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);

        return res.ExitCode == 0;
    }

    /// <inheritdoc />
    public async Task<bool> ExtractAudioFromWebAsync(string videoUrl, string outputAudioPath, string languageCode, bool setOriginalLanguageTag, bool isAudioDescription, IProgress<double> progress, CancellationToken cancellationToken)
    {
        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(videoUrl, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogError("URL validation failed for '{Url}'", videoUrl);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "URL validation threw exception for '{Url}'", videoUrl);
            return false;
        }

        _logger.LogInformation("Extracting audio from '{Input}' to '{Output}' with language '{Lang}'", videoUrl, outputAudioPath, languageCode);

        // Build ffmpeg arguments
        var args = new List<string>
        {
            "-i",
            videoUrl,
            "-vn",
            "-acodec",
            "copy",
            "-metadata:s:a:0",
            $"language={languageCode}"
        };

        var dispositions = new List<string>();

        if (setOriginalLanguageTag)
        {
            dispositions.Add("original");
        }

        if (isAudioDescription)
        {
            dispositions.Add("visual_impaired");
        }

        if (dispositions.Count > 0)
        {
            args.Add("-disposition:a:0");
            args.Add(string.Join("+", dispositions));
        }

        args.Add("-f");
        args.Add("matroska");
        args.Add("-y"); // Force overwrite Temp Path.
        args.Add(outputAudioPath);

        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);
        return res.ExitCode == 0;
    }

    /// <inheritdoc />
    public async Task<LocalMediaInfo?> GetMediaInfoAsync(string urlOrPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            _logger.LogError("URL or path cannot be null or empty.");
            return null;
        }

        string actualUrlOrPath = urlOrPath;
        if (urlOrPath.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && File.Exists(urlOrPath))
        {
            try
            {
                actualUrlOrPath = (await File.ReadAllTextAsync(urlOrPath, cancellationToken).ConfigureAwait(false)).Trim();
                _logger.LogDebug("Read URL from .strm file: {Url}", actualUrlOrPath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to read .strm file at {Path}", urlOrPath);
                return null;
            }
        }

        _logger.LogDebug("Probing media info for '{UrlOrPath}' ", actualUrlOrPath);

        // Security check: If it's not a verified local file path, it must be a valid URL
        if (!File.Exists(actualUrlOrPath))
        {
            try
            {
                if (!await _urlValidationService.ValidateUrlAsync(actualUrlOrPath, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogError("Validation failed for '{Input}' (not a local file and URL validation failed)", actualUrlOrPath);
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Validation threw exception for '{Input}'", actualUrlOrPath);
                return null;
            }
        }

        // Arguments to get stream info in JSON format
        // We remove -select_streams v:0 to support audio-only files
        string[] args =
        [
            "-v", "error",
            "-show_entries", "stream=width,height,duration,codec_type:format=duration,size",
            "-of", "json",
            actualUrlOrPath
        ];

        var res = await ExecuteFFmpegAsync(args, cancellationToken, true).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger.LogWarning("ffprobe failed for '{UrlOrPath}' with exit code {ExitCode}. Error: {Error}", actualUrlOrPath, res.ExitCode, res.Error);
            return null;
        }

        if (string.IsNullOrWhiteSpace(res.Output))
        {
            _logger.LogWarning("ffprobe returned empty output for '{UrlOrPath}'.", actualUrlOrPath);
            return null;
        }

        var result = JsonSerializer.Deserialize<FfprobeOutput>(res.Output);

        if (result?.Streams == null || result.Streams.Count == 0)
        {
            _logger.LogWarning("No streams found for '{UrlOrPath}' or JSON parsing failed.", actualUrlOrPath);
            return null;
        }

        // Prefer video stream for width/height, but take duration from any stream or format
        var videoStream = result.Streams.FirstOrDefault(s => s.CodecType == "video");
        var firstStream = result.Streams[0];
        var format = result.Format;

        TimeSpan? duration = null;

        // Try to get duration from format first (usually most reliable)
        if (double.TryParse(format?.Duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var formatDuration))
        {
            duration = TimeSpan.FromSeconds(formatDuration);
        }
        else
        {
            // Fallback to streams
            foreach (var stream in result.Streams)
            {
                if (double.TryParse(stream.Duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var streamDuration))
                {
                    duration = TimeSpan.FromSeconds(streamDuration);
                    break;
                }
            }
        }

        long? fileSize = null;
        if (long.TryParse(format?.Size, out var formatSize))
        {
            fileSize = formatSize;
        }
        else if (File.Exists(urlOrPath))
        {
            // Fallback for local files if ffprobe doesn't provide size
            try
            {
                fileSize = new FileInfo(urlOrPath).Length;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not get file size for local file '{UrlOrPath}'.", urlOrPath);
            }
        }

        return new LocalMediaInfo
        {
            FilePath = urlOrPath,
            Width = videoStream?.Width,
            Height = videoStream?.Height,
            Duration = duration,
            FileSize = fileSize
        };
    }

}
