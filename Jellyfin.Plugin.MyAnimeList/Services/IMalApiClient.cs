using Jellyfin.Plugin.MyAnimeList.Models;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Official MyAnimeList API v2 HTTP client abstraction.
/// </summary>
public interface IMalApiClient
{
    Task<List<MalAnimeListEntry>> GetUserAnimeListAsync(
        string username,
        string? accessToken = null,
        string? statusFilter = null,
        bool includeNsfw = false,
        CancellationToken cancellationToken = default);

    Task<MalOAuthTokenResponse> ExchangeCodeForTokenAsync(
        string authorizationCode,
        string codeVerifier,
        string? redirectUri = null,
        CancellationToken cancellationToken = default);

    Task<MalOAuthTokenResponse> RefreshTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken = default);

    Task<MalUserProfile> GetAuthenticatedUserAsync(
        string accessToken,
        CancellationToken cancellationToken = default);

    Task<MalListStatus> UpdateAnimeListStatusAsync(
        int animeId,
        string accessToken,
        int? score = null,
        string? status = null,
        int? numWatchedEpisodes = null,
        CancellationToken cancellationToken = default);

    Task<List<MalAnimeNode>> SearchAnimeAsync(
        string query,
        int limit = 6,
        bool includeNsfw = true,
        CancellationToken cancellationToken = default);

    Task<(bool Success, int StatusCode, string Message)> TestClientIdAsync(
        string? clientIdOverride = null,
        CancellationToken cancellationToken = default);
}
