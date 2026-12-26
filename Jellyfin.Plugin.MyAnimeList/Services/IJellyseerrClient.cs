using Jellyfin.Plugin.MyAnimeList.Models;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Client abstraction for forwarding missing anime requests to Jellyseerr / Overseerr / Seerr.
/// </summary>
public interface IJellyseerrClient
{
    bool IsConfigured { get; }

    Task<JellyseerrTestResultDto> TestConnectionAsync(CancellationToken cancellationToken = default);

    Task<JellyseerrRequestOutcome> SearchAndRequestAsync(
        string title,
        string? englishTitle,
        string? malMediaType,
        int? year,
        CancellationToken cancellationToken = default);
}
