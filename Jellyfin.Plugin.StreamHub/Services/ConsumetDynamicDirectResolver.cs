using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamHub.Configuration;
using Jellyfin.Plugin.StreamHub.Features.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services;

/// <summary>
/// Request-time resolution behind Consumet playback URLs. It maps the Consumet provider and
/// episode id to a native direct API source when configured, and returns null so the caller
/// can fall back to Consumet when the mapping is disabled or the native source fails.
/// </summary>
public sealed class ConsumetDynamicDirectResolver
{
    internal const string DefaultProviderMap = "hianime=zoko,zoro=zoko";
    private static readonly Regex MappingPartRegex = new(@"\A([a-z0-9][a-z0-9._-]{0,40})=(zoko)\z", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex HiAnimeHashRegex = new(@"data-hash\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ZokoUrlRegex = new(@"\Ahttps://zokoanime\.video/stream/mal/(\d{1,9})/(\d{1,4})/(?:sub|dub)(?:\?|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly IReadOnlyDictionary<string, IAnimeSource> _sources;
    private readonly SafeHttp _http;
    private readonly ILogger<ConsumetDynamicDirectResolver> _logger;
    private readonly VideoHealth? _health;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime ExpiresUtc, int MalId, int EpisodeNumber)> _serverMappingCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime ExpiresUtc, DynamicDirectInput Input)> _directCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _inFlightLocks = new(StringComparer.OrdinalIgnoreCase);

    internal void Invalidate(string provider, string episodeId, string category)
    {
        var cat = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase) ? "dub" : "sub";
        _directCache.TryRemove($"{provider}|{episodeId}|{cat}|1", out _);
        _directCache.TryRemove($"{provider}|{episodeId}|{cat}|0", out _);
    }

    public ConsumetDynamicDirectResolver(IEnumerable<IAnimeSource> sources, SafeHttp http, ILogger<ConsumetDynamicDirectResolver> logger, VideoHealth? health = null)
    {
        _sources = sources.ToDictionary(source => source.Id, StringComparer.OrdinalIgnoreCase);
        _http = http;
        _logger = logger;
        _health = health;
    }

    internal sealed record DynamicDirectInput(ResolvedVideo Primary, ResolvedVideo? Alternate, string SourceId, int MalId, int EpisodeNumber);

    internal static IReadOnlyDictionary<string, string> ParseProviderMap(string? raw)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        foreach (var part in raw.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = MappingPartRegex.Match(part);
            if (match.Success)
            {
                result[match.Groups[1].Value] = match.Groups[2].Value.ToLowerInvariant();
            }
        }

        return result;
    }

    internal static bool IsDirectEnabledFor(PluginConfiguration config, string provider, out string sourceId)
    {
        sourceId = string.Empty;
        if (!config.ConsumetDynamicDirectEnabled || string.IsNullOrWhiteSpace(provider))
        {
            return false;
        }

        if (!ParseProviderMap(config.ConsumetDynamicDirectProviderMap).TryGetValue(provider.Trim(), out var mapped))
        {
            return false;
        }

        if (WatermarkPolicyHelper.IsWatermarkedProvider(mapped, config)
            && !WatermarkPolicyHelper.IsWatermarkedProvider(provider, config))
        {
            return false;
        }

        sourceId = mapped;
        return SourceRegistry.IsEnabled(sourceId, config.Streaming);
    }

    internal static (int MalId, int EpisodeNumber)? ParseHiAnimeServerMapping(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        // hianime.fm returns JSON {"status":true,"html":"<div ... data-hash=\"...\">"} where quotes are backslash-escaped.
        var body = html.Trim();
        if (body.StartsWith('{'))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("html", out var htmlProp) && htmlProp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    body = htmlProp.GetString() ?? body;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                body = body.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\/", "/", StringComparison.Ordinal);
            }
        }

        var found = new HashSet<(int MalId, int EpisodeNumber)>();
        foreach (Match hash in HiAnimeHashRegex.Matches(body))
        {
            string decoded;
            try
            {
                decoded = Encoding.UTF8.GetString(Convert.FromBase64String(hash.Groups[1].Value));
            }
            catch (FormatException)
            {
                continue;
            }

            var zoko = ZokoUrlRegex.Match(decoded);
            if (!zoko.Success
                || !int.TryParse(zoko.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var malId)
                || !int.TryParse(zoko.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var epNumber)
                || malId <= 0
                || epNumber <= 0)
            {
                continue;
            }

            found.Add((malId, epNumber));
        }

        return found.Count == 1 ? found.First() : null;
    }

    internal Task<DynamicDirectInput?> TryResolveAsync(
        string provider,
        string episodeId,
        string category,
        CancellationToken cancellationToken,
        bool includeAlternate = true) =>
        TryResolveAsync(provider, episodeId, category, Plugin.Instance?.Configuration ?? new PluginConfiguration(), cancellationToken, includeAlternate);

    internal async Task<DynamicDirectInput?> TryResolveAsync(
        string provider,
        string episodeId,
        string category,
        PluginConfiguration config,
        CancellationToken cancellationToken,
        bool includeAlternate = true)
    {
        if (!IsDirectEnabledFor(config, provider, out var sourceId)
            || sourceId != "zoko"
            || !_sources.TryGetValue(sourceId, out var source)
            || source is not HiAnimeSource hiAnime)
        {
            return null;
        }

        if (MkvRemuxHelper.IsDirectSourceBlocked(sourceId))
        {
            _logger.LogDebug("Skipping direct lookup for {Provider}/{EpisodeId}: source {Source} is negative-cached.", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(sourceId));
            return null;
        }

        if (_health is not null && !_health.Usable(sourceId))
        {
            _logger.LogDebug("Skipping direct lookup for {Provider}/{EpisodeId}: source {Source} is unhealthy.", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(sourceId));
            return FallbackOrThrow(config);
        }

        var isDub = string.Equals(category, "dub", StringComparison.OrdinalIgnoreCase);
        var normCat = isDub ? "dub" : "sub";
        var cacheKey = $"{provider}|{episodeId}|{normCat}|{(includeAlternate ? "1" : "0")}";
        var fullCacheKey = $"{provider}|{episodeId}|{normCat}|1";
        if (_directCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            _logger.LogDebug("Using cached direct source {Source} for {Provider}/{EpisodeId} ({Category})", LogSanitizer.Sanitize(cached.Input.SourceId), LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(normCat));
            return cached.Input;
        }

        if (!includeAlternate && _directCache.TryGetValue(fullCacheKey, out var fullCached) && fullCached.ExpiresUtc > DateTime.UtcNow)
        {
            _logger.LogDebug("Using cached full direct source {Source} for {Provider}/{EpisodeId} ({Category})", LogSanitizer.Sanitize(fullCached.Input.SourceId), LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(normCat));
            return fullCached.Input;
        }

        var gate = _inFlightLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_directCache.TryGetValue(cacheKey, out cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                return cached.Input;
            }

            if (!includeAlternate && _directCache.TryGetValue(fullCacheKey, out fullCached) && fullCached.ExpiresUtc > DateTime.UtcNow)
            {
                return fullCached.Input;
            }

            var timeoutSeconds = Math.Clamp(config.ConsumetDynamicDirectTimeoutSeconds, 3, 60);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var ct = timeout.Token;

            (int MalId, int EpisodeNumber) mapping;
            if (_serverMappingCache.TryGetValue(episodeId, out var mapEntry) && mapEntry.ExpiresUtc > DateTime.UtcNow)
            {
                mapping = (mapEntry.MalId, mapEntry.EpisodeNumber);
            }
            else
            {
                var html = await _http.TextAsync(
                    new Uri("https://hianime.fm/api/theme/episode/servers?episodeId=" + Uri.EscapeDataString(episodeId)),
                    ct,
                    open: true,
                    limit: TimeSpan.FromSeconds(Math.Min(8, timeoutSeconds))).ConfigureAwait(false);
                if (ParseHiAnimeServerMapping(html) is not { } parsed)
                {
                    _logger.LogInformation("Dynamic direct lookup found no native mapping for Consumet provider {Provider}/{EpisodeId}; falling back to Consumet", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId));
                    return FallbackOrThrow(config);
                }

                mapping = parsed;
                _serverMappingCache[episodeId] = (DateTime.UtcNow.AddHours(6), mapping.MalId, mapping.EpisodeNumber);
            }

            var nativeId = $"{mapping.MalId.ToString(CultureInfo.InvariantCulture)}-{mapping.EpisodeNumber.ToString(CultureInfo.InvariantCulture)}";
            var primaryTask = isDub ? hiAnime.ResolveDubAsync(nativeId, ct) : hiAnime.ResolveAsync(nativeId, ct);
            Task<IReadOnlyList<ResolvedVideo>>? alternateTask = includeAlternate
                ? (isDub ? hiAnime.ResolveAsync(nativeId, ct) : hiAnime.ResolveDubAsync(nativeId, ct))
                : null;
            try
            {
                if (alternateTask is not null)
                {
                    var firstDone = await Task.WhenAny(primaryTask, alternateTask).ConfigureAwait(false);
                    if (firstDone == primaryTask)
                    {
                        await primaryTask.ConfigureAwait(false);
                        // Give the alternate track a short grace window so slow dub/sub lookups never delay playback start.
                        if (!alternateTask.IsCompleted)
                        {
                            await Task.WhenAny(alternateTask, Task.Delay(TimeSpan.FromSeconds(2), ct)).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        await primaryTask.ConfigureAwait(false);
                    }
                }
                else
                {
                    await primaryTask.ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsRecoverable(ex))
            {
                _logger.LogDebug(ex, "Dynamic native direct lookup partially failed for {Provider}/{EpisodeId} ({Category})", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(normCat));
            }

            var primary = primaryTask.IsCompletedSuccessfully ? primaryTask.Result.FirstOrDefault() : null;
            if (primary is null)
            {
                _logger.LogInformation("Dynamic direct source {Source} had no playable stream for Consumet provider {Provider}/{EpisodeId} ({Category}); falling back to Consumet", LogSanitizer.Sanitize(sourceId), LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(normCat));
                return FallbackOrThrow(config);
            }

            var alternate = alternateTask is not null && alternateTask.IsCompletedSuccessfully ? alternateTask.Result.FirstOrDefault() : null;
            var result = new DynamicDirectInput(primary, alternate, sourceId, mapping.MalId, mapping.EpisodeNumber);
            _directCache[cacheKey] = (DateTime.UtcNow.AddMinutes(15), result);
            _logger.LogInformation(
                "Dynamic direct source {Source} selected for Consumet provider {Provider}/{EpisodeId} ({Category}, MAL {Mal}, ep {Ep}, dual={Dual})",
                LogSanitizer.Sanitize(sourceId),
                LogSanitizer.Sanitize(provider),
                LogSanitizer.Sanitize(episodeId),
                LogSanitizer.Sanitize(normCat),
                mapping.MalId,
                mapping.EpisodeNumber,
                alternate is not null);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _logger.LogInformation("Dynamic direct lookup failed for Consumet provider {Provider}/{EpisodeId} ({Category}); falling back to Consumet: {Error}", LogSanitizer.Sanitize(provider), LogSanitizer.Sanitize(episodeId), LogSanitizer.Sanitize(normCat), LogSanitizer.Sanitize(ex.Message));
            return FallbackOrThrow(config);
        }
        finally
        {
            gate.Release();
        }
    }

    private static DynamicDirectInput? FallbackOrThrow(PluginConfiguration config) =>
        config.ConsumetDynamicDirectFallbackToConsumet
            ? null
            : throw new ProviderException("Native direct source is unavailable and Consumet fallback is disabled.");

    private static bool IsRecoverable(Exception ex) =>
        ex is ProviderException or HttpRequestException or OperationCanceledException or IOException or UriFormatException or RegexMatchTimeoutException;
}
