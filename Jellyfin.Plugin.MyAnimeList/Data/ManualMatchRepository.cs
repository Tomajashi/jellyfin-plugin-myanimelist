using System.Text.Json;
using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Data;

/// <summary>
/// Thread-safe JSON store for manual MAL ID -> Jellyfin library item overrides.
/// </summary>
public class ManualMatchRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly ILogger<ManualMatchRepository> _logger;
    private readonly object _lock = new();
    private Dictionary<int, ManualMatchRecord> _matches = new();

    public ManualMatchRepository(IApplicationPaths appPaths, ILogger<ManualMatchRepository> logger)
        : this(Path.Combine(appPaths.DataPath, "myanimelist", "manual-matches.json"), logger)
    {
    }

    public ManualMatchRepository(string filePath, ILogger<ManualMatchRepository> logger)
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

    public Dictionary<int, Guid> GetMap()
    {
        lock (_lock)
        {
            return _matches.ToDictionary(kv => kv.Key, kv => kv.Value.JellyfinItemId);
        }
    }

    public List<ManualMatchRecord> GetAll()
    {
        lock (_lock)
        {
            return _matches.Values
                .OrderByDescending(m => m.UpdatedAtUtc)
                .Select(Clone)
                .ToList();
        }
    }

    public ManualMatchRecord SetMatch(int malId, Guid jellyfinItemId, string? jellyfinTitle = null)
    {
        if (malId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(malId), "MalId must be positive.");
        }

        if (jellyfinItemId == Guid.Empty)
        {
            throw new ArgumentException("JellyfinItemId must not be empty.", nameof(jellyfinItemId));
        }

        lock (_lock)
        {
            var record = new ManualMatchRecord
            {
                MalId = malId,
                JellyfinItemId = jellyfinItemId,
                JellyfinTitle = jellyfinTitle,
                UpdatedAtUtc = DateTime.UtcNow,
            };

            _matches[malId] = record;
            PersistLocked();
            return Clone(record);
        }
    }

    public bool RemoveMatch(int malId)
    {
        lock (_lock)
        {
            var removed = _matches.Remove(malId);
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
                _matches = new Dictionary<int, ManualMatchRecord>();
                return;
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                var items = JsonSerializer.Deserialize<List<ManualMatchRecord>>(json, JsonOptions) ?? [];
                _matches = items
                    .Where(m => m.MalId > 0 && m.JellyfinItemId != Guid.Empty)
                    .ToDictionary(m => m.MalId, m => m);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load manual matches from {FilePath}", _filePath);
                _matches = new Dictionary<int, ManualMatchRecord>();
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
        var json = JsonSerializer.Serialize(_matches.Values.ToList(), JsonOptions);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, _filePath, overwrite: true);
    }

    private static ManualMatchRecord Clone(ManualMatchRecord src) => new()
    {
        MalId = src.MalId,
        JellyfinItemId = src.JellyfinItemId,
        JellyfinTitle = src.JellyfinTitle,
        UpdatedAtUtc = src.UpdatedAtUtc,
    };
}
