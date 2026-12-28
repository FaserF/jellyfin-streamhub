using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Converters;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.External.Models;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Wrap;
using Jellyfin.Plugin.StreamHub.Services;

namespace MediathekView.Api.External;

public partial class MediathekViewApiClient
{
    /// <summary>
    /// Validates the given or configured Zapp API server URL by calling its channelInfoList endpoint.
    /// The server must respond with a status code 200 and a parsable JSON body (a dictionary of channel info entries).
    /// </summary>
    /// <param name="baseUrlOverride">Optional base URL to validate. When null or empty, the configured Zapp base URL is used.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous check.</returns>
    /// <exception cref="MediathekConnectionException">Thrown when the server is not reachable.</exception>
    /// <exception cref="MediathekApiException">Thrown when the server responds with an unexpected status code or a non-parsable body, or when the configured base URL is invalid.</exception>
    public async Task CheckZappConnectionAsync(string? baseUrlOverride, CancellationToken cancellationToken)
    {
        var baseUrl = GetZappBaseUrl(string.IsNullOrWhiteSpace(baseUrlOverride)
            ? _optionsMonitor.CurrentValue.ZappApiBaseUrl
            : baseUrlOverride);
        var channelsUrl = baseUrl + "/v1/channelInfoList";
        _logger.LogDebug("Checking Zapp API server availability at: {Url}", LogSanitizer.Sanitize(channelsUrl));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_optionsMonitor.CurrentValue.ConnectionCheckTimeoutSeconds));

        try
        {
            using var response = await _httpClient.GetAsync(channelsUrl, timeoutCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Zapp connection check failed with status code {StatusCode}", response.StatusCode);
                throw new MediathekApiException($"The Zapp API server at '{baseUrl}' responded with status code {response.StatusCode}.", response.StatusCode);
            }

            var responseStream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            Dictionary<string, ZappChannelInfo> channels;
            try
            {
                channels = await JsonSerializer.DeserializeAsync<Dictionary<string, ZappChannelInfo>>(responseStream, _jsonSerializerOptions, timeoutCts.Token).ConfigureAwait(false)
                    ?? throw new MediathekApiException($"The Zapp API server at '{baseUrl}' returned a non-parsable response body.");
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "The Zapp API server at {BaseUrl} returned a non-parsable response body", LogSanitizer.Sanitize(baseUrl));
                throw new MediathekApiException($"The Zapp API server at '{baseUrl}' returned a non-parsable response body.", ex);
            }

            _logger.LogDebug("Zapp connection check succeeded with {Count} channels", channels.Count);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "The Zapp API server at {BaseUrl} is not reachable", LogSanitizer.Sanitize(baseUrl));
            throw new MediathekConnectionException($"The Zapp API server at '{baseUrl}' is not reachable.", ex);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError("The connection check of the Zapp API server at {BaseUrl} timed out", LogSanitizer.Sanitize(baseUrl));
            throw new MediathekConnectionException($"The Zapp API server at '{baseUrl}' did not respond within {_optionsMonitor.CurrentValue.ConnectionCheckTimeoutSeconds} seconds.");
        }
    }

    private static QueryResultDto FilterResults(QueryResultDto dto, ApiQueryDto apiQueryDto)
    {
        var excludes = apiQueryDto.Queries.Where(q => q.IsExclude).ToList();
        if (excludes.Count == 0)
        {
            return dto;
        }

        var filteredResults = dto.Results.Where(item =>
        {
            return !excludes.Any(exclude => MatchesExclude(item, exclude));
        }).ToList();

        return dto with { Results = filteredResults };
    }

    private static bool MatchesExclude(ResultItemDto item, QueryFieldsDto exclude)
    {
        if (string.IsNullOrWhiteSpace(exclude.Query))
        {
            return false;
        }

        foreach (var field in exclude.Fields)
        {
            var valueToSearch = field switch
            {
                QueryFieldType.Title => item.Title,
                QueryFieldType.Topic => item.Topic,
                QueryFieldType.Description => item.Description,
                QueryFieldType.Channel => item.Channel,
                _ => string.Empty
            };

            if (valueToSearch.Contains(exclude.Query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<long> GetStreamSizeAsync(string streamUrl, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Retrieving stream size for URL: {StreamUrl}", streamUrl);
            var url = StreamSizeEndpoint + Uri.EscapeDataString(streamUrl);

            using var response = await _resiliencePolicy.ExecuteAsync(
                async ct => await _httpClient.GetAsync(url, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("API request failed with status code {StatusCode}", response.StatusCode);
                throw new MediathekApiException($"API request failed with status code {response.StatusCode}", response.StatusCode);
            }

            var responseStream = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!long.TryParse(responseStream, out var fileSize))
            {
                _logger.LogError("Failed to parse stream size from response: {Response}", responseStream);
                throw new MediathekParsingException("Failed to parse stream size from API response.");
            }

            return fileSize;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "A network error occurred while calling the MediathekViewWeb API");
            throw new MediathekConnectionException("A network error occurred while calling the MediathekViewWeb API", ex);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "A parsing error occurred while deserializing the MediathekViewWeb API response");
            throw new MediathekParsingException("A parsing error occurred while deserializing the MediathekViewWeb API response", ex);
        }
        catch (Exception ex) when (ex is not MediathekException)
        {
            _logger.LogError(ex, "An unexpected error occurred while calling the MediathekViewWeb API");
            throw new MediathekApiException("An unexpected error occurred while calling the MediathekViewWeb API", ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<string>> GetChannelsAsync(CancellationToken cancellationToken)
    {
        var cache = _channelsCache;
        if (cache != null && DateTimeOffset.UtcNow < cache.Expiry)
        {
            return cache.Items;
        }

        await _channelsSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cache = _channelsCache;
            if (cache != null && DateTimeOffset.UtcNow < cache.Expiry)
            {
                return cache.Items;
            }

            _logger.LogDebug("Retrieving channels from: {Url}", ChannelsEndpoint);

            using var response = await _resiliencePolicy.ExecuteAsync(
                async ct => await _httpClient.GetAsync(ChannelsEndpoint, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Channels API request failed with status code {StatusCode}", response.StatusCode);
                throw new MediathekApiException($"Channels API request failed with status code {response.StatusCode}", response.StatusCode);
            }

            var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var apiResponse = await JsonSerializer.DeserializeAsync<ApiChannelsResponse>(responseStream, _jsonSerializerOptions, cancellationToken).ConfigureAwait(false);

            if (apiResponse?.Channels == null)
            {
                return Array.Empty<string>();
            }

            var items = apiResponse.Channels.AsReadOnly();
            _channelsCache = new CacheEntry(items, DateTimeOffset.UtcNow.AddHours(24));
            return items;
        }
        catch (Exception ex) when (ex is not MediathekException)
        {
            _logger.LogError(ex, "An unexpected error occurred while calling the channels API");
            throw new MediathekApiException("An unexpected error occurred while calling the channels API", ex);
        }
        finally
        {
            _channelsSemaphore.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<string>> GetTopicsAsync(CancellationToken cancellationToken)
    {
        var cache = _topicsCache;
        if (cache != null && DateTimeOffset.UtcNow < cache.Expiry)
        {
            return cache.Items;
        }

        await _topicsSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cache = _topicsCache;
            if (cache != null && DateTimeOffset.UtcNow < cache.Expiry)
            {
                return cache.Items;
            }

            _logger.LogDebug("Retrieving topics from: {Url}", TopicsEndpoint);

            using var response = await _resiliencePolicy.ExecuteAsync(
                async ct => await _httpClient.GetAsync(TopicsEndpoint, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Topics API request failed with status code {StatusCode}", response.StatusCode);
                throw new MediathekApiException($"Topics API request failed with status code {response.StatusCode}", response.StatusCode);
            }

            var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var apiResponse = await JsonSerializer.DeserializeAsync<ApiTopicsResponse>(responseStream, _jsonSerializerOptions, cancellationToken).ConfigureAwait(false);

            if (apiResponse?.Topics == null)
            {
                return Array.Empty<string>();
            }

            var items = apiResponse.Topics.AsReadOnly();
            _topicsCache = new CacheEntry(items, DateTimeOffset.UtcNow.AddHours(24));
            return items;
        }
        catch (Exception ex) when (ex is not MediathekException)
        {
            _logger.LogError(ex, "An unexpected error occurred while calling the topics API");
            throw new MediathekApiException("An unexpected error occurred while calling the topics API", ex);
        }
        finally
        {
            _topicsSemaphore.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<ZappChannelDto>> GetZappChannelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Retrieving Zapp channels from: {Url}", ZappChannelsEndpoint);

            using var response = await _resiliencePolicy.ExecuteAsync(
                async ct => await _httpClient.GetAsync(ZappChannelsEndpoint, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Zapp API request failed with status code {StatusCode}", response.StatusCode);
                throw new MediathekApiException($"Zapp API request failed with status code {response.StatusCode}", response.StatusCode);
            }

            var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var channels = await JsonSerializer.DeserializeAsync<Dictionary<string, ZappChannelInfo>>(responseStream, _jsonSerializerOptions, cancellationToken).ConfigureAwait(false);

            if (channels == null)
            {
                return Array.Empty<ZappChannelDto>();
            }

            return channels.Select(kvp => new ZappChannelDto
            {
                Id = kvp.Key,
                Name = kvp.Value.Name ?? kvp.Key,
                StreamUrl = kvp.Value.StreamUrl ?? string.Empty
            }).ToList();
        }
        catch (Exception ex) when (ex is not MediathekException)
        {
            _logger.LogError(ex, "An unexpected error occurred while calling the Zapp API for channels");
            throw new MediathekApiException("An unexpected error occurred while calling the Zapp API for channels", ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<ZappShowDto>> GetCurrentZappShowAsync(string channelId, CancellationToken cancellationToken)
    {
        try
        {
            var url = ZappShowsEndpoint + channelId;
            _logger.LogDebug("Retrieving current Zapp show for channel {ChannelId} from: {Url}", channelId, url);

            using var response = await _resiliencePolicy.ExecuteAsync(
                async ct => await _httpClient.GetAsync(url, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Zapp API request failed with status code {StatusCode}", response.StatusCode);
                throw new MediathekApiException($"Zapp API request failed with status code {response.StatusCode}", response.StatusCode);
            }

            var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var showResponse = await JsonSerializer.DeserializeAsync<ZappShowResponse>(responseStream, _jsonSerializerOptions, cancellationToken).ConfigureAwait(false);

            if (showResponse?.Shows == null || showResponse.Shows.Count == 0)
            {
                return [];
            }

            return showResponse.Shows.Select(s => new ZappShowDto
            {
                Title = s.Title ?? "Unknown",
                Subtitle = s.Subtitle,
                Description = s.Description,
                StartTime = TryParseDateTimeOffset(s.StartTime),
                EndTime = TryParseDateTimeOffset(s.EndTime)
            }).ToList();
        }
        catch (Exception ex) when (ex is not MediathekException)
        {
            _logger.LogError(ex, "An unexpected error occurred while calling the Zapp API for show info");
            throw new MediathekApiException("An unexpected error occurred while calling the Zapp API for show info", ex);
        }
    }

    private static DateTimeOffset? TryParseDateTimeOffset(string? input)
    {
        if (DateTimeOffset.TryParse(input, out var result))
        {
            return result;
        }

        return null;
    }

    private sealed record CacheEntry(IReadOnlyCollection<string> Items, DateTimeOffset Expiry);
}
