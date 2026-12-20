using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.StreamHub.Features.Streaming;

/// <summary>
/// Shared base class for TMDB-keyed direct film/TV streaming providers.
/// Centralizes catalog identity, HLS playlist verification, subtitle fallback, and ResolvedVideo construction.
/// </summary>
public abstract class TmdbFilmSourceBase(SafeHttp http) : IFilmSource
{
    protected SafeHttp Http { get; } = http;

    public abstract string Id { get; }

    public virtual string Name => StreamingProviderCatalog.Label(Id);

    public abstract Task<IReadOnlyList<ResolvedVideo>> ResolveAsync(Film film, int? season, int? episode, CancellationToken ct);

    protected async Task<IReadOnlyList<ResolvedVideo>> VerifyAndBuildAsync(
        Uri stream,
        string quality,
        IReadOnlyDictionary<string, string> headers,
        Film film,
        int? season,
        int? episode,
        IReadOnlyList<Subtitle>? subtitles,
        CancellationToken ct,
        bool fetchFallbackSubtitles = false)
    {
        await StreamingParsingHelpers.EnsureHlsPlaylistAsync(Http, stream, headers, ct).ConfigureAwait(false);
        var tracks = subtitles ?? (fetchFallbackSubtitles
            ? await StreamingParsingHelpers.FetchFallbackSubtitlesAsync(Http, film, season, episode, ct).ConfigureAwait(false)
            : []);

        return [new ResolvedVideo(stream, quality, headers, false, true, tracks)];
    }
}
