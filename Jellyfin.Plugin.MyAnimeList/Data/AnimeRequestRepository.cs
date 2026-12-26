using System.Text.Json;
using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Data;

/// <summary>
/// Thread-safe JSON store for built-in anime requests inside Jellyfin.
/// </summary>
public class AnimeRequestRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly ILogger<AnimeRequestRepository> _logger;
    private readonly object _lock = new();
    private Dictionary<Guid, AnimeRequest> _requests = new();

    public AnimeRequestRepository(IApplicationPaths appPaths, ILogger<AnimeRequestRepository> logger)
        : this(Path.Combine(appPaths.DataPath, "myanimelist", "requests.json"), logger)
    {
    }

    public AnimeRequestRepository(string filePath, ILogger<AnimeRequestRepository> logger)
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

    public List<AnimeRequest> GetAll()
    {
        lock (_lock)
        {
            return _requests.Values
                .OrderByDescending(r => r.CreatedAtUtc)
                .Select(Clone)
                .ToList();
        }
    }

    public List<AnimeRequest> GetByUser(Guid userId)
    {
        lock (_lock)
        {
            return _requests.Values
                .Where(r => r.RequestedByUserId == userId)
                .OrderByDescending(r => r.CreatedAtUtc)
                .Select(Clone)
                .ToList();
        }
    }

    public AnimeRequest? GetById(Guid requestId)
    {
        lock (_lock)
        {
            return _requests.TryGetValue(requestId, out var req) ? Clone(req) : null;
        }
    }

    public AnimeRequest? GetActiveByMalId(int malId)
    {
        lock (_lock)
        {
            var found = _requests.Values
                .Where(r => r.MalId == malId && r.Status != AnimeRequestStatus.Declined)
                .OrderByDescending(r => r.UpdatedAtUtc)
                .FirstOrDefault();

            return found != null ? Clone(found) : null;
        }
    }

    public Dictionary<int, AnimeRequest> GetLatestByMalIdMap()
    {
        lock (_lock)
        {
            var map = new Dictionary<int, AnimeRequest>();
            foreach (var req in _requests.Values.OrderByDescending(r => r.UpdatedAtUtc))
            {
                map.TryAdd(req.MalId, Clone(req));
            }

            return map;
        }
    }

    public AnimeRequest Upsert(AnimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_lock)
        {
            if (request.Id == Guid.Empty)
            {
                request.Id = Guid.NewGuid();
            }

            request.UpdatedAtUtc = DateTime.UtcNow;
            _requests[request.Id] = Clone(request);
            PersistLocked();
            return Clone(request);
        }
    }

    public int MarkAvailableForMalIds(IEnumerable<int> inLibraryMalIds)
    {
        var idSet = inLibraryMalIds as HashSet<int> ?? new HashSet<int>(inLibraryMalIds);
        if (idSet.Count == 0)
        {
            return 0;
        }

        lock (_lock)
        {
            var changed = 0;
            foreach (var req in _requests.Values)
            {
                if (idSet.Contains(req.MalId)
                    && req.Status is AnimeRequestStatus.Pending or AnimeRequestStatus.Approved or AnimeRequestStatus.SubmittedToSeerr)
                {
                    req.Status = AnimeRequestStatus.Available;
                    req.UpdatedAtUtc = DateTime.UtcNow;
                    changed++;
                }
            }

            if (changed > 0)
            {
                PersistLocked();
            }

            return changed;
        }
    }

    public bool Delete(Guid requestId)
    {
        lock (_lock)
        {
            var removed = _requests.Remove(requestId);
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
                _requests = new Dictionary<Guid, AnimeRequest>();
                return;
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                var items = JsonSerializer.Deserialize<List<AnimeRequest>>(json, JsonOptions) ?? [];
                _requests = items
                    .Where(r => r.Id != Guid.Empty)
                    .ToDictionary(r => r.Id, r => r);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load anime requests from {FilePath}", _filePath);
                _requests = new Dictionary<Guid, AnimeRequest>();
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
        var json = JsonSerializer.Serialize(_requests.Values.ToList(), JsonOptions);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, _filePath, overwrite: true);
    }

    private static AnimeRequest Clone(AnimeRequest r) => new()
    {
        Id = r.Id,
        MalId = r.MalId,
        Title = r.Title,
        EnglishTitle = r.EnglishTitle,
        MediaType = r.MediaType,
        PictureUrl = r.PictureUrl,
        Year = r.Year,
        RequestedByUserId = r.RequestedByUserId,
        RequestedByUsername = r.RequestedByUsername,
        Status = r.Status,
        ExternalProvider = r.ExternalProvider,
        ExternalRequestId = r.ExternalRequestId,
        ExternalTmdbId = r.ExternalTmdbId,
        Notes = r.Notes,
        CreatedAtUtc = r.CreatedAtUtc,
        UpdatedAtUtc = r.UpdatedAtUtc,
    };
}
