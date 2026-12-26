using System.Text.Json;
using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Data;

/// <summary>
/// Thread-safe JSON store for per-user MyAnimeList account links and OAuth tokens.
/// </summary>
public class UserAccountRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly ILogger<UserAccountRepository> _logger;
    private readonly object _lock = new();
    private Dictionary<Guid, UserMalAccount> _accounts = new();

    public UserAccountRepository(IApplicationPaths appPaths, ILogger<UserAccountRepository> logger)
        : this(Path.Combine(appPaths.DataPath, "myanimelist", "accounts.json"), logger)
    {
    }

    public UserAccountRepository(string filePath, ILogger<UserAccountRepository> logger)
    {
        _filePath = filePath;
        _logger = logger;
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        Load();
    }

    public UserMalAccount? GetAccount(Guid jellyfinUserId)
    {
        lock (_lock)
        {
            return _accounts.TryGetValue(jellyfinUserId, out var account)
                ? Clone(account)
                : null;
        }
    }

    public List<UserMalAccount> GetAllAccounts()
    {
        lock (_lock)
        {
            return _accounts.Values.Select(Clone).ToList();
        }
    }

    public void SaveAccount(UserMalAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.JellyfinUserId == Guid.Empty)
        {
            throw new ArgumentException("JellyfinUserId must not be empty.", nameof(account));
        }

        lock (_lock)
        {
            _accounts[account.JellyfinUserId] = Clone(account);
            PersistLocked();
        }
    }

    public bool RemoveAccount(Guid jellyfinUserId)
    {
        lock (_lock)
        {
            var removed = _accounts.Remove(jellyfinUserId);
            if (removed)
            {
                PersistLocked();
            }

            return removed;
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath))
            {
                _accounts = new Dictionary<Guid, UserMalAccount>();
                return;
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                var list = JsonSerializer.Deserialize<List<UserMalAccount>>(json, JsonOptions) ?? [];
                _accounts = list
                    .Where(a => a.JellyfinUserId != Guid.Empty)
                    .ToDictionary(a => a.JellyfinUserId, a => a);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load MyAnimeList user accounts from {FilePath}", _filePath);
                _accounts = new Dictionary<Guid, UserMalAccount>();
            }
        }
    }

    private void PersistLocked()
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{_filePath}.tmp.{Guid.NewGuid():N}";
        var json = JsonSerializer.Serialize(_accounts.Values.ToList(), JsonOptions);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, _filePath, overwrite: true);
    }

    private static UserMalAccount Clone(UserMalAccount src) => new()
    {
        JellyfinUserId = src.JellyfinUserId,
        MalUsername = src.MalUsername,
        MalUserId = src.MalUserId,
        AccessToken = src.AccessToken,
        RefreshToken = src.RefreshToken,
        TokenExpiresAtUtc = src.TokenExpiresAtUtc,
        AutoSyncScores = src.AutoSyncScores,
        LastSyncedUtc = src.LastSyncedUtc,
    };
}
