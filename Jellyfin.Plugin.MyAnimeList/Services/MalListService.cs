using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// High-level service managing per-user MAL account links, OAuth token refresh, and cached anime lists.
/// </summary>
public class MalListService
{
    private readonly IMalApiClient _malApiClient;
    private readonly UserAccountRepository _accountRepository;
    private readonly MalPkceHelper _pkceHelper;
    private readonly IMemoryCache _cache;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly ILogger<MalListService> _logger;

    public MalListService(
        IMalApiClient malApiClient,
        UserAccountRepository accountRepository,
        MalPkceHelper pkceHelper,
        IMemoryCache cache,
        ILogger<MalListService> logger)
        : this(
            malApiClient,
            accountRepository,
            pkceHelper,
            cache,
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            logger)
    {
    }

    public MalListService(
        IMalApiClient malApiClient,
        UserAccountRepository accountRepository,
        MalPkceHelper pkceHelper,
        IMemoryCache cache,
        Func<PluginConfiguration> configProvider,
        ILogger<MalListService> logger)
    {
        _malApiClient = malApiClient;
        _accountRepository = accountRepository;
        _pkceHelper = pkceHelper;
        _cache = cache;
        _configProvider = configProvider;
        _logger = logger;
    }

    public UserMalAccountStatusDto GetAccountStatus(Guid jellyfinUserId)
    {
        var clientIdConfigured = !string.IsNullOrWhiteSpace(_configProvider().MalClientId);
        var account = _accountRepository.GetAccount(jellyfinUserId);
        if (account == null)
        {
            return new UserMalAccountStatusDto
            {
                JellyfinUserId = jellyfinUserId,
                IsLinked = false,
                ClientIdConfigured = clientIdConfigured,
            };
        }

        return new UserMalAccountStatusDto
        {
            JellyfinUserId = account.JellyfinUserId,
            MalUsername = account.MalUsername,
            IsLinked = !string.IsNullOrWhiteSpace(account.MalUsername) || account.HasOAuthToken,
            OAuthConnected = account.HasOAuthToken,
            AutoSyncScores = account.AutoSyncScores,
            ClientIdConfigured = clientIdConfigured,
            LastSyncedUtc = account.LastSyncedUtc,
        };
    }

    public async Task<UserMalAccountStatusDto> LinkPublicUsernameAsync(
        Guid jellyfinUserId,
        string malUsername,
        bool autoSyncScores = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(malUsername))
        {
            throw new ArgumentException("MyAnimeList username is required.", nameof(malUsername));
        }

        var trimmed = malUsername.Trim();

        // Validate that the public list can be queried with the configured MAL Client ID.
        var config = _configProvider();
        var entries = await _malApiClient.GetUserAnimeListAsync(
            trimmed,
            accessToken: null,
            statusFilter: null,
            includeNsfw: config.IncludeNsfw,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var existing = _accountRepository.GetAccount(jellyfinUserId);
        var updated = new UserMalAccount
        {
            JellyfinUserId = jellyfinUserId,
            MalUsername = trimmed,
            MalUserId = existing?.MalUserId,
            AccessToken = existing != null && string.Equals(existing.MalUsername, trimmed, StringComparison.OrdinalIgnoreCase)
                ? existing.AccessToken
                : null,
            RefreshToken = existing != null && string.Equals(existing.MalUsername, trimmed, StringComparison.OrdinalIgnoreCase)
                ? existing.RefreshToken
                : null,
            TokenExpiresAtUtc = existing != null && string.Equals(existing.MalUsername, trimmed, StringComparison.OrdinalIgnoreCase)
                ? existing.TokenExpiresAtUtc
                : null,
            AutoSyncScores = autoSyncScores,
            LastSyncedUtc = DateTime.UtcNow,
        };

        _accountRepository.SaveAccount(updated);
        SetCachedList(jellyfinUserId, entries);

        return GetAccountStatus(jellyfinUserId);
    }

    public OAuthStartResult StartOAuthFlow(Guid jellyfinUserId, string? redirectUriOverride = null)
    {
        var config = _configProvider();
        var redirectUri = !string.IsNullOrWhiteSpace(redirectUriOverride)
            ? redirectUriOverride
            : config.MalRedirectUri;

        var (url, state) = _pkceHelper.CreateAuthorizationSession(jellyfinUserId, config.MalClientId, redirectUri);
        return new OAuthStartResult
        {
            AuthorizeUrl = url,
            State = state,
        };
    }

    public async Task<UserMalAccountStatusDto> CompleteOAuthFlowAsync(
        string authorizationCode,
        string state,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(authorizationCode))
        {
            throw new ArgumentException("Authorization code is required.", nameof(authorizationCode));
        }

        if (!_pkceHelper.TryConsumeSession(state, out var session) || session == null)
        {
            throw new InvalidOperationException("OAuth state is invalid or expired. Please restart the MyAnimeList login flow.");
        }

        var tokenResponse = await _malApiClient.ExchangeCodeForTokenAsync(
            authorizationCode,
            session.CodeVerifier,
            session.RedirectUri,
            cancellationToken).ConfigureAwait(false);

        var profile = await _malApiClient.GetAuthenticatedUserAsync(tokenResponse.AccessToken, cancellationToken).ConfigureAwait(false);
        var existing = _accountRepository.GetAccount(session.JellyfinUserId);

        var account = new UserMalAccount
        {
            JellyfinUserId = session.JellyfinUserId,
            MalUsername = profile.Name,
            MalUserId = profile.Id,
            AccessToken = tokenResponse.AccessToken,
            RefreshToken = tokenResponse.RefreshToken,
            TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, tokenResponse.ExpiresIn)),
            AutoSyncScores = existing?.AutoSyncScores ?? true,
            LastSyncedUtc = DateTime.UtcNow,
        };

        _accountRepository.SaveAccount(account);
        InvalidateCache(session.JellyfinUserId);

        return GetAccountStatus(session.JellyfinUserId);
    }

    public bool UnlinkAccount(Guid jellyfinUserId)
    {
        InvalidateCache(jellyfinUserId);
        return _accountRepository.RemoveAccount(jellyfinUserId);
    }

    public async Task<List<MalAnimeListEntry>> GetAnimeListForUserAsync(
        Guid jellyfinUserId,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default,
        bool? includeNsfwOverride = null)
    {
        var config = _configProvider();
        var includeNsfw = includeNsfwOverride ?? config.IncludeNsfw;
        var cacheKey = GetCacheKey(jellyfinUserId, includeNsfw);
        if (!forceRefresh && _cache.TryGetValue<List<MalAnimeListEntry>>(cacheKey, out var cached) && cached != null)
        {
            return cached;
        }

        var account = _accountRepository.GetAccount(jellyfinUserId)
            ?? throw new InvalidOperationException("No MyAnimeList account is linked for this Jellyfin user.");

        var accessToken = await EnsureValidAccessTokenAsync(account, cancellationToken).ConfigureAwait(false);
        var targetUser = !string.IsNullOrWhiteSpace(accessToken) ? "@me" : account.MalUsername;

        var entries = await _malApiClient.GetUserAnimeListAsync(
            targetUser,
            accessToken,
            statusFilter: null,
            includeNsfw: includeNsfw,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        account.LastSyncedUtc = DateTime.UtcNow;
        _accountRepository.SaveAccount(account);
        SetCachedList(jellyfinUserId, entries, includeNsfw);

        return entries;
    }

    public async Task<MalListStatus> UpdateScoreAsync(
        Guid jellyfinUserId,
        int malAnimeId,
        int score,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        var account = _accountRepository.GetAccount(jellyfinUserId)
            ?? throw new InvalidOperationException("No MyAnimeList account is linked for this Jellyfin user.");

        var accessToken = await EnsureValidAccessTokenAsync(account, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new InvalidOperationException("OAuth 2.0 connection is required to push score updates to MyAnimeList.");
        }

        var updatedStatus = await _malApiClient.UpdateAnimeListStatusAsync(
            malAnimeId,
            accessToken,
            score: score,
            status: status,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        InvalidateCache(jellyfinUserId);
        return updatedStatus;
    }

    public async Task<MalListStatus> AddOrUpdateAnimeAsync(
        Guid jellyfinUserId,
        int malAnimeId,
        string status,
        int? score = null,
        CancellationToken cancellationToken = default)
    {
        var account = _accountRepository.GetAccount(jellyfinUserId)
            ?? throw new InvalidOperationException("No MyAnimeList account is linked for this Jellyfin user.");

        var accessToken = await EnsureValidAccessTokenAsync(account, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new InvalidOperationException("OAuth 2.0 connection is required to add anime to your MyAnimeList.");
        }

        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? "plan_to_watch" : status.Trim().ToLowerInvariant();
        var updatedStatus = await _malApiClient.UpdateAnimeListStatusAsync(
            malAnimeId,
            accessToken,
            score: score is >= 1 and <= 10 ? score : null,
            status: normalizedStatus,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        InvalidateCache(jellyfinUserId);
        return updatedStatus;
    }

    public void InvalidateCache(Guid jellyfinUserId)
    {
        _cache.Remove(GetCacheKey(jellyfinUserId, false));
        _cache.Remove(GetCacheKey(jellyfinUserId, true));
    }

    private async Task<string?> EnsureValidAccessTokenAsync(UserMalAccount account, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(account.AccessToken))
        {
            return null;
        }

        var needsRefresh = account.TokenExpiresAtUtc.HasValue
            && account.TokenExpiresAtUtc.Value <= DateTime.UtcNow.AddMinutes(5);

        if (!needsRefresh)
        {
            return account.AccessToken;
        }

        if (string.IsNullOrWhiteSpace(account.RefreshToken))
        {
            _logger.LogWarning("MAL OAuth token for Jellyfin user {UserId} is expired and has no refresh token.", account.JellyfinUserId);
            return account.AccessToken;
        }

        _logger.LogInformation("Refreshing MAL OAuth token for Jellyfin user {UserId}.", account.JellyfinUserId);
        var refreshed = await _malApiClient.RefreshTokenAsync(account.RefreshToken, cancellationToken).ConfigureAwait(false);
        account.AccessToken = refreshed.AccessToken;
        if (!string.IsNullOrWhiteSpace(refreshed.RefreshToken))
        {
            account.RefreshToken = refreshed.RefreshToken;
        }

        account.TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, refreshed.ExpiresIn));
        _accountRepository.SaveAccount(account);
        return account.AccessToken;
    }

    private void SetCachedList(Guid jellyfinUserId, List<MalAnimeListEntry> entries, bool includeNsfw = false)
    {
        var minutes = Math.Clamp(_configProvider().ListCacheMinutes, 1, 1440);
        _cache.Set(GetCacheKey(jellyfinUserId, includeNsfw), entries, TimeSpan.FromMinutes(minutes));
    }

    private static string GetCacheKey(Guid jellyfinUserId, bool includeNsfw = false)
        => $"mal:animelist:{jellyfinUserId:N}:{(includeNsfw ? "nsfw" : "sfw")}";
}
