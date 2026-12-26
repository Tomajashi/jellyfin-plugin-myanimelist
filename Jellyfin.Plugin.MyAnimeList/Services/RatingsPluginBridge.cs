using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Integrates with K3ntas/jellyfin-plugin-ratings (via live DI reflection on RatingsRepository,
/// or fallback direct read/write of DataPath/ratings/ratings.json) and optionally mirrors to
/// Jellyfin's native UserData.Rating via IUserDataManager.
/// </summary>
public class RatingsPluginBridge : IRatingsPluginBridge
{
    private const string RatingsRepoTypeName = "Jellyfin.Plugin.Ratings.Data.RatingsRepository";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly IServiceProvider? _serviceProvider;
    private readonly ILibraryManager? _libraryManager;
    private readonly IUserManager? _userManager;
    private readonly IUserDataManager? _userDataManager;
    private readonly string _ratingsJsonPath;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly ILogger<RatingsPluginBridge> _logger;
    private readonly object _fileLock = new();

    private object? _cachedRatingsRepo;
    private bool _repoLookupAttempted;

    public RatingsPluginBridge(
        IServiceProvider serviceProvider,
        IApplicationPaths appPaths,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ILogger<RatingsPluginBridge> logger)
        : this(
            serviceProvider,
            Path.Combine(appPaths.DataPath, "ratings", "ratings.json"),
            libraryManager,
            userManager,
            userDataManager,
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            logger)
    {
    }

    public RatingsPluginBridge(
        IServiceProvider? serviceProvider,
        string ratingsJsonPath,
        ILibraryManager? libraryManager,
        IUserManager? userManager,
        IUserDataManager? userDataManager,
        Func<PluginConfiguration> configProvider,
        ILogger<RatingsPluginBridge> logger)
    {
        _serviceProvider = serviceProvider;
        _ratingsJsonPath = ratingsJsonPath;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _configProvider = configProvider;
        _logger = logger;
    }

    public bool IsRatingsPluginDetected => ResolveRatingsRepository() != null || File.Exists(_ratingsJsonPath);

    public string ActiveMode
    {
        get
        {
            var cfg = _configProvider();
            if (cfg.SyncWithRatingsPlugin)
            {
                if (ResolveRatingsRepository() != null)
                {
                    return "RatingsPluginDI";
                }

                if (File.Exists(_ratingsJsonPath))
                {
                    return "RatingsPluginFile";
                }
            }

            return cfg.MirrorToNativeJellyfinRating ? "NativeUserData" : "None";
        }
    }

    public JellyfinRatingRecord? GetUserRating(Guid userId, LibraryMatchResult match)
    {
        if (!match.IsInLibrary || !match.JellyfinItemId.HasValue)
        {
            return null;
        }

        var itemId = match.JellyfinItemId.Value;
        var cfg = _configProvider();

        if (cfg.SyncWithRatingsPlugin)
        {
            var repo = ResolveRatingsRepository();
            if (repo != null)
            {
                var fromDi = ReadFromRatingsRepository(repo, userId, itemId, match);
                if (fromDi != null)
                {
                    return fromDi;
                }
            }
            else if (File.Exists(_ratingsJsonPath))
            {
                var fromFile = ReadFromRatingsJsonFile(userId, itemId, match);
                if (fromFile != null)
                {
                    return fromFile;
                }
            }
        }

        if (cfg.MirrorToNativeJellyfinRating)
        {
            return ReadFromNativeUserData(userId, itemId);
        }

        return null;
    }

    public async Task SetUserRatingAsync(
        Guid userId,
        LibraryMatchResult match,
        double rating,
        DateTime? ratedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (!match.IsInLibrary || !match.JellyfinItemId.HasValue)
        {
            return;
        }

        var clamped = Math.Round(Math.Clamp(rating, 0.1, 10.0), 1, MidpointRounding.AwayFromZero);
        var itemId = match.JellyfinItemId.Value;
        var cfg = _configProvider();

        if (cfg.SyncWithRatingsPlugin)
        {
            var repo = ResolveRatingsRepository();
            if (repo != null)
            {
                await WriteToRatingsRepositoryAsync(repo, userId, itemId, clamped, match, ratedAtUtc).ConfigureAwait(false);
            }
            else if (File.Exists(_ratingsJsonPath) || Directory.Exists(Path.GetDirectoryName(_ratingsJsonPath)))
            {
                WriteToRatingsJsonFile(userId, itemId, clamped, match, ratedAtUtc);
            }
        }

        if (cfg.MirrorToNativeJellyfinRating)
        {
            WriteToNativeUserData(userId, itemId, clamped, cancellationToken);
        }
    }

    private object? ResolveRatingsRepository()
    {
        if (_repoLookupAttempted)
        {
            return _cachedRatingsRepo;
        }

        _repoLookupAttempted = true;
        if (_serviceProvider == null)
        {
            return null;
        }

        try
        {
            var repoType = AppDomain.CurrentDomain
                .GetAssemblies()
                .Select(a => a.GetType(RatingsRepoTypeName, throwOnError: false))
                .FirstOrDefault(t => t != null);

            if (repoType != null)
            {
                _cachedRatingsRepo = _serviceProvider.GetService(repoType);
                if (_cachedRatingsRepo != null)
                {
                    _logger.LogInformation("Connected live to K3ntas/jellyfin-plugin-ratings RatingsRepository via DI.");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not resolve K3ntas/jellyfin-plugin-ratings RatingsRepository from DI.");
        }

        return _cachedRatingsRepo;
    }

    private JellyfinRatingRecord? ReadFromRatingsRepository(
        object repo,
        Guid userId,
        Guid itemId,
        LibraryMatchResult match)
    {
        try
        {
            var method = repo.GetType().GetMethod(
                "GetUserRating",
                BindingFlags.Public | BindingFlags.Instance);

            if (method == null)
            {
                return null;
            }

            var parameters = method.GetParameters();
            var args = new object?[parameters.Length];
            if (parameters.Length >= 2)
            {
                args[0] = userId;
                args[1] = itemId;
            }

            if (parameters.Length >= 3)
            {
                args[2] = match.TmdbId;
            }

            if (parameters.Length >= 4)
            {
                args[3] = match.ImdbId;
            }

            if (parameters.Length >= 5)
            {
                args[4] = match.AniDbId;
            }

            var result = method.Invoke(repo, args);
            if (result == null)
            {
                return null;
            }

            var ratingProp = result.GetType().GetProperty("Rating");
            var updatedProp = result.GetType().GetProperty("UpdatedAt");
            var ratingObj = ratingProp?.GetValue(result);
            if (ratingObj == null)
            {
                return null;
            }

            var ratingVal = Convert.ToDouble(ratingObj);
            if (ratingVal <= 0)
            {
                return null;
            }

            var updatedAt = updatedProp?.GetValue(result) as DateTime?;
            return new JellyfinRatingRecord
            {
                ItemId = itemId,
                Rating = ratingVal,
                UpdatedAtUtc = updatedAt?.ToUniversalTime(),
                Source = "RatingsPluginDI",
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed reading rating from RatingsRepository via reflection for item {ItemId}", itemId);
            return null;
        }
    }

    private async Task WriteToRatingsRepositoryAsync(
        object repo,
        Guid userId,
        Guid itemId,
        double rating,
        LibraryMatchResult match,
        DateTime? ratedAtUtc)
    {
        try
        {
            var method = repo.GetType().GetMethod(
                "SetRatingAsync",
                BindingFlags.Public | BindingFlags.Instance);

            if (method == null)
            {
                return;
            }

            var parameters = method.GetParameters();
            var args = new object?[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                args[i] = p.Name switch
                {
                    "userId" => userId,
                    "itemId" => itemId,
                    "rating" => p.ParameterType == typeof(int)
                        ? (int)Math.Round(rating, MidpointRounding.AwayFromZero)
                        : rating,
                    "tmdbId" => match.TmdbId,
                    "imdbId" => match.ImdbId,
                    "aniDbId" => match.AniDbId,
                    "ratedAt" => ratedAtUtc,
                    _ => p.HasDefaultValue ? p.DefaultValue : null,
                };
            }

            var invokeResult = method.Invoke(repo, args);
            if (invokeResult is Task task)
            {
                await task.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed writing rating to RatingsRepository via reflection for item {ItemId}", itemId);
        }
    }

    private JellyfinRatingRecord? ReadFromRatingsJsonFile(Guid userId, Guid itemId, LibraryMatchResult match)
    {
        lock (_fileLock)
        {
            var list = LoadRatingsFileLocked();
            var found = FindMatchingEntry(list, userId, itemId, match);
            if (found == null || found.Rating <= 0)
            {
                return null;
            }

            return new JellyfinRatingRecord
            {
                ItemId = itemId,
                Rating = found.Rating,
                UpdatedAtUtc = found.UpdatedAt.ToUniversalTime(),
                Source = "RatingsPluginFile",
            };
        }
    }

    private void WriteToRatingsJsonFile(
        Guid userId,
        Guid itemId,
        double rating,
        LibraryMatchResult match,
        DateTime? ratedAtUtc)
    {
        lock (_fileLock)
        {
            var list = LoadRatingsFileLocked();
            var now = ratedAtUtc?.ToUniversalTime() ?? DateTime.UtcNow;
            var existing = FindMatchingEntry(list, userId, itemId, match);

            if (existing != null)
            {
                existing.ItemId = itemId;
                existing.Rating = rating;
                existing.UpdatedAt = now;
                existing.TmdbId ??= match.TmdbId;
                existing.ImdbId ??= match.ImdbId;
                existing.AniDbId ??= match.AniDbId;
                existing.Title ??= match.JellyfinTitle;
                existing.Year ??= match.ProductionYear;
                existing.MediaType ??= match.JellyfinMediaType;
            }
            else
            {
                list.Add(new RatingsPluginEntry
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    ItemId = itemId,
                    TmdbId = match.TmdbId,
                    ImdbId = match.ImdbId,
                    AniDbId = match.AniDbId,
                    Rating = rating,
                    Title = match.JellyfinTitle,
                    Year = match.ProductionYear,
                    MediaType = match.JellyfinMediaType,
                    IsExternal = false,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }

            var dir = Path.GetDirectoryName(_ratingsJsonPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = $"{_ratingsJsonPath}.tmp.{Guid.NewGuid():N}";
            var json = JsonSerializer.Serialize(list, JsonOptions);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, _ratingsJsonPath, overwrite: true);
        }
    }

    private List<RatingsPluginEntry> LoadRatingsFileLocked()
    {
        if (!File.Exists(_ratingsJsonPath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(_ratingsJsonPath);
            return JsonSerializer.Deserialize<List<RatingsPluginEntry>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse ratings.json at {Path}", _ratingsJsonPath);
            return [];
        }
    }

    private static RatingsPluginEntry? FindMatchingEntry(
        List<RatingsPluginEntry> list,
        Guid userId,
        Guid itemId,
        LibraryMatchResult match)
    {
        var exact = list.FirstOrDefault(r => r.UserId == userId && r.ItemId == itemId);
        if (exact != null)
        {
            return exact;
        }

        if (!string.IsNullOrWhiteSpace(match.TmdbId))
        {
            var byTmdb = list.FirstOrDefault(r => r.UserId == userId && string.Equals(r.TmdbId, match.TmdbId, StringComparison.OrdinalIgnoreCase));
            if (byTmdb != null)
            {
                return byTmdb;
            }
        }

        if (!string.IsNullOrWhiteSpace(match.ImdbId))
        {
            var byImdb = list.FirstOrDefault(r => r.UserId == userId && string.Equals(r.ImdbId, match.ImdbId, StringComparison.OrdinalIgnoreCase));
            if (byImdb != null)
            {
                return byImdb;
            }
        }

        if (!string.IsNullOrWhiteSpace(match.AniDbId))
        {
            var byAniDb = list.FirstOrDefault(r => r.UserId == userId && string.Equals(r.AniDbId, match.AniDbId, StringComparison.OrdinalIgnoreCase));
            if (byAniDb != null)
            {
                return byAniDb;
            }
        }

        return null;
    }

    private JellyfinRatingRecord? ReadFromNativeUserData(Guid userId, Guid itemId)
    {
        if (_userManager == null || _libraryManager == null || _userDataManager == null)
        {
            return null;
        }

        try
        {
            var user = _userManager.GetUserById(userId);
            var item = _libraryManager.GetItemById(itemId);
            if (user == null || item == null)
            {
                return null;
            }

            var userData = _userDataManager.GetUserData(user, item);
            if (userData?.Rating is > 0)
            {
                return new JellyfinRatingRecord
                {
                    ItemId = itemId,
                    Rating = userData.Rating.Value,
                    UpdatedAtUtc = userData.LastPlayedDate?.ToUniversalTime(),
                    Source = "NativeUserData",
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed reading native UserData.Rating for item {ItemId}", itemId);
        }

        return null;
    }

    private void WriteToNativeUserData(Guid userId, Guid itemId, double rating, CancellationToken cancellationToken)
    {
        if (_userManager == null || _libraryManager == null || _userDataManager == null)
        {
            return;
        }

        try
        {
            var user = _userManager.GetUserById(userId);
            var item = _libraryManager.GetItemById(itemId);
            if (user == null || item == null)
            {
                return;
            }

            var userData = _userDataManager.GetUserData(user, item);
            if (userData == null)
            {
                return;
            }

            userData.Rating = rating;
            _userDataManager.SaveUserData(user, item, userData, UserDataSaveReason.UpdateUserRating, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed mirroring rating to native UserData.Rating for item {ItemId}", itemId);
        }
    }

    /// <summary>
    /// Exact JSON schema matching K3ntas/jellyfin-plugin-ratings Models/UserRating.cs
    /// with ExtensionData to preserve any future fields untouched.
    /// </summary>
    private sealed class RatingsPluginEntry
    {
        [JsonPropertyName("id")]
        public Guid Id { get; set; }

        [JsonPropertyName("userId")]
        public Guid UserId { get; set; }

        [JsonPropertyName("itemId")]
        public Guid ItemId { get; set; }

        [JsonPropertyName("tmdbId")]
        public string? TmdbId { get; set; }

        [JsonPropertyName("imdbId")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("aniDbId")]
        public string? AniDbId { get; set; }

        [JsonPropertyName("rating")]
        public double Rating { get; set; }

        [JsonPropertyName("reviewText")]
        public string? ReviewText { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("year")]
        public int? Year { get; set; }

        [JsonPropertyName("mediaType")]
        public string? MediaType { get; set; }

        [JsonPropertyName("posterUrl")]
        public string? PosterUrl { get; set; }

        [JsonPropertyName("isExternal")]
        public bool IsExternal { get; set; }

        [JsonPropertyName("createdAt")]
        public DateTime CreatedAt { get; set; }

        [JsonPropertyName("updatedAt")]
        public DateTime UpdatedAt { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }
}
