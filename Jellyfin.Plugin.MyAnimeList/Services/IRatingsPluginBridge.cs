using Jellyfin.Plugin.MyAnimeList.Models;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Abstraction bridging K3ntas/jellyfin-plugin-ratings and Jellyfin native UserData.Rating.
/// </summary>
public interface IRatingsPluginBridge
{
    bool IsRatingsPluginDetected { get; }

    string ActiveMode { get; }

    JellyfinRatingRecord? GetUserRating(
        Guid userId,
        LibraryMatchResult match);

    Task SetUserRatingAsync(
        Guid userId,
        LibraryMatchResult match,
        double rating,
        DateTime? ratedAtUtc = null,
        CancellationToken cancellationToken = default);
}
