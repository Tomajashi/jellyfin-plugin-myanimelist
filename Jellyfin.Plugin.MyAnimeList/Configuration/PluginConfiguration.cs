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
}
