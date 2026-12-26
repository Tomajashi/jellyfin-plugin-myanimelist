using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MyAnimeList.Configuration;

/// <summary>
/// Configuration for the Jellyfin MyAnimeList plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the official MyAnimeList API v2 Client ID.
    /// </summary>
    public string MalClientId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional MyAnimeList OAuth 2.0 Client Secret.
    /// </summary>
    public string MalClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the OAuth 2.0 redirect URI registered in MyAnimeList API settings.
    /// </summary>
    public string MalRedirectUri { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the cache duration in minutes for fetched MAL anime lists.
    /// </summary>
    public int ListCacheMinutes { get; set; } = 30;

    /// <summary>
    /// Gets or sets a value indicating whether NSFW entries should be requested from the MAL API.
    /// </summary>
    public bool IncludeNsfw { get; set; }

    /// <summary>
    /// Gets or sets the minimum fuzzy title similarity (0.5 - 1.0) required to consider an anime matched in the library.
    /// </summary>
    public double LibraryMatchConfidenceThreshold { get; set; } = 0.85;

    /// <summary>
    /// Gets or sets a value indicating whether missing anime requests should also be forwarded to Jellyseerr/Overseerr.
    /// </summary>
    public bool EnableJellyseerr { get; set; }

    /// <summary>
    /// Gets or sets the base URL of the Jellyseerr / Overseerr / Seerr instance (e.g. http://jellyseerr:5055).
    /// </summary>
    public string JellyseerrUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the API key for Jellyseerr / Overseerr / Seerr.
    /// </summary>
    public string JellyseerrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether built-in requests are automatically marked Approved.
    /// </summary>
    public bool AutoApproveBuiltInRequests { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether automatic score synchronization is enabled.
    /// </summary>
    public bool EnableScoreSync { get; set; } = true;

    /// <summary>
    /// Gets or sets the default score synchronization direction.
    /// </summary>
    public ScoreSyncDirection ScoreSyncDirection { get; set; } = ScoreSyncDirection.Bidirectional;

    /// <summary>
    /// Gets or sets how conflicts are resolved when both MAL and Jellyfin have differing scores.
    /// </summary>
    public ScoreConflictStrategy ScoreConflictStrategy { get; set; } = ScoreConflictStrategy.PreferNewest;

    /// <summary>
    /// Gets or sets a value indicating whether to integrate with K3ntas/jellyfin-plugin-ratings.
    /// </summary>
    public bool SyncWithRatingsPlugin { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to also read/mirror Jellyfin's native UserData.Rating field.
    /// </summary>
    public bool MirrorToNativeJellyfinRating { get; set; } = true;
}
