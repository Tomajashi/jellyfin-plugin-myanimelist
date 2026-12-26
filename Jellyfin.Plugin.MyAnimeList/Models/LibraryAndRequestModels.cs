using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MyAnimeList.Models;

/// <summary>
/// Lightweight projection of a Jellyfin library Series or Movie used for matching.
/// </summary>
public class LibraryItemCandidate
{
    public Guid ItemId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? OriginalTitle { get; set; }

    public string MediaType { get; set; } = "Series";

    public int? ProductionYear { get; set; }

    public Dictionary<string, string> ProviderIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Result of matching a MyAnimeList entry against the Jellyfin library.
/// </summary>
public class LibraryMatchResult
{
    public bool IsInLibrary { get; set; }

    public Guid? JellyfinItemId { get; set; }

    public string? JellyfinTitle { get; set; }

    public string? JellyfinMediaType { get; set; }

    public int? ProductionYear { get; set; }

    public string MatchMethod { get; set; } = "None";

    public double Confidence { get; set; }

    public string? TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public string? AniDbId { get; set; }
}

/// <summary>
/// Enriched MAL anime entry combining MAL metadata, user list status, Jellyfin library match, and request status.
/// </summary>
public class MalLibraryItemDto
{
    public int MalId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? EnglishTitle { get; set; }

    public string? JapaneseTitle { get; set; }

    public string? PictureUrl { get; set; }

    public string? MediaType { get; set; }

    public int NumEpisodes { get; set; }

    public int? Year { get; set; }

    public double? MalMeanScore { get; set; }

    public string ListStatus { get; set; } = string.Empty;

    public int UserScore { get; set; }

    public int EpisodesWatched { get; set; }

    public DateTime? ListUpdatedAt { get; set; }

    public List<string> Genres { get; set; } = [];

    public string MalUrl => $"https://myanimelist.net/anime/{MalId}";

    public LibraryMatchResult LibraryMatch { get; set; } = new();

    public AnimeRequestDto? Request { get; set; }
}

public class MalListQueryResultDto
{
    public string MalUsername { get; set; } = string.Empty;

    public int TotalCount { get; set; }

    public int InLibraryCount { get; set; }

    public int MissingCount { get; set; }

    public int FilteredCount { get; set; }

    public DateTime? LastSyncedUtc { get; set; }

    public List<MalLibraryItemDto> Items { get; set; } = [];
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AnimeRequestStatus
{
    Pending,
    SubmittedToSeerr,
    Approved,
    Available,
    Declined,
}

public class AnimeRequest
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("englishTitle")]
    public string? EnglishTitle { get; set; }

    [JsonPropertyName("mediaType")]
    public string MediaType { get; set; } = "tv";

    [JsonPropertyName("pictureUrl")]
    public string? PictureUrl { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("requestedByUserId")]
    public Guid RequestedByUserId { get; set; }

    [JsonPropertyName("requestedByUsername")]
    public string RequestedByUsername { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public AnimeRequestStatus Status { get; set; } = AnimeRequestStatus.Pending;

    [JsonPropertyName("externalProvider")]
    public string? ExternalProvider { get; set; }

    [JsonPropertyName("externalRequestId")]
    public string? ExternalRequestId { get; set; }

    [JsonPropertyName("externalTmdbId")]
    public int? ExternalTmdbId { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    [JsonPropertyName("createdAtUtc")]
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("updatedAtUtc")]
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AnimeRequestDto
{
    public Guid Id { get; set; }

    public int MalId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? EnglishTitle { get; set; }

    public string MediaType { get; set; } = "tv";

    public string? PictureUrl { get; set; }

    public int? Year { get; set; }

    public Guid RequestedByUserId { get; set; }

    public string RequestedByUsername { get; set; } = string.Empty;

    public AnimeRequestStatus Status { get; set; }

    public string? ExternalProvider { get; set; }

    public string? ExternalRequestId { get; set; }

    public int? ExternalTmdbId { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public static AnimeRequestDto FromEntity(AnimeRequest r) => new()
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

public class CreateAnimeRequestDto
{
    public int MalId { get; set; }

    public string? Title { get; set; }

    public string? EnglishTitle { get; set; }

    public string? MediaType { get; set; }

    public string? PictureUrl { get; set; }

    public int? Year { get; set; }

    public string? Notes { get; set; }
}

public class UpdateAnimeRequestStatusDto
{
    public AnimeRequestStatus Status { get; set; }

    public string? Notes { get; set; }
}

public class LinkAccountRequestDto
{
    public string MalUsername { get; set; } = string.Empty;

    public bool AutoSyncScores { get; set; } = true;
}

public class JellyseerrRequestOutcome
{
    public bool Success { get; set; }

    public bool AlreadyRequested { get; set; }

    public bool AlreadyAvailable { get; set; }

    public int? TmdbId { get; set; }

    public string? ExternalRequestId { get; set; }

    public string Message { get; set; } = string.Empty;
}

public class JellyseerrTestResultDto
{
    public bool Connected { get; set; }

    public string? Version { get; set; }

    public string Message { get; set; } = string.Empty;
}
