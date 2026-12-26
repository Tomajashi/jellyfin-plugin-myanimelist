using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Generates and tracks OAuth 2.0 PKCE sessions for MyAnimeList API v2.
/// MyAnimeList currently supports only the "plain" PKCE challenge method (43-128 unreserved ASCII chars).
/// </summary>
public class MalPkceHelper
{
    private const string AuthorizeEndpoint = "https://myanimelist.net/v1/oauth2/authorize";
    private const string UnreservedChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, PendingOAuthSession> _sessions = new(StringComparer.Ordinal);

    public static string GenerateCodeVerifier(int length = 64)
    {
        if (length is < 43 or > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "PKCE code_verifier must be between 43 and 128 characters.");
        }

        return GenerateRandomString(length);
    }

    public static string GenerateState(int length = 32) => GenerateRandomString(length);

    public (string AuthorizeUrl, string State) CreateAuthorizationSession(
        Guid jellyfinUserId,
        string clientId,
        string? redirectUri = null)
    {
        if (jellyfinUserId == Guid.Empty)
        {
            throw new ArgumentException("Jellyfin user ID must not be empty.", nameof(jellyfinUserId));
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException("MyAnimeList Client ID is not configured.");
        }

        PruneExpiredSessions();

        var state = GenerateState();
        var verifier = GenerateCodeVerifier();
        var session = new PendingOAuthSession(
            jellyfinUserId,
            verifier,
            string.IsNullOrWhiteSpace(redirectUri) ? null : redirectUri.Trim(),
            DateTime.UtcNow.Add(SessionLifetime));

        _sessions[state] = session;

        var query = new List<string>
        {
            "response_type=code",
            $"client_id={Uri.EscapeDataString(clientId.Trim())}",
            $"state={Uri.EscapeDataString(state)}",
            $"code_challenge={Uri.EscapeDataString(verifier)}",
            "code_challenge_method=plain",
        };

        if (!string.IsNullOrEmpty(session.RedirectUri))
        {
            query.Add($"redirect_uri={Uri.EscapeDataString(session.RedirectUri)}");
        }

        var url = $"{AuthorizeEndpoint}?{string.Join("&", query)}";
        return (url, state);
    }

    public bool TryConsumeSession(string state, out PendingOAuthSession? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(state))
        {
            return false;
        }

        if (!_sessions.TryRemove(state, out var found))
        {
            return false;
        }

        if (found.ExpiresAtUtc < DateTime.UtcNow)
        {
            return false;
        }

        session = found;
        return true;
    }

    private void PruneExpiredSessions()
    {
        var now = DateTime.UtcNow;
        foreach (var kvp in _sessions)
        {
            if (kvp.Value.ExpiresAtUtc < now)
            {
                _sessions.TryRemove(kvp.Key, out _);
            }
        }
    }

    private static string GenerateRandomString(int length)
    {
        var chars = new char[length];
        var bytes = RandomNumberGenerator.GetBytes(length);
        for (var i = 0; i < length; i++)
        {
            chars[i] = UnreservedChars[bytes[i] % UnreservedChars.Length];
        }

        return new string(chars);
    }

    public sealed record PendingOAuthSession(
        Guid JellyfinUserId,
        string CodeVerifier,
        string? RedirectUri,
        DateTime ExpiresAtUtc);
}
