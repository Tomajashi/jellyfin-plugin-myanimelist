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

    public List<int> SeasonNumbers { get; set; } = [];

    public List<string> SeasonNames { get; set; } = [];

    public List<string> Genres { get; set; } = [];

    public bool IsPlayed { get; set; }

    public double? NativeUserRating { get; set; }

    public Dictionary<string, string> ProviderIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Result of matching a MyAnimeList entry against the Jellyfin library.
/// </summary>
public class LibraryMatchResult
{
    [JsonPropertyName("isInLibrary")]
    public bool IsInLibrary { get; set; }

    [JsonPropertyName("jellyfinItemId")]
    public Guid? JellyfinItemId { get; set; }

    [JsonPropertyName("jellyfinTitle")]
    public string? JellyfinTitle { get; set; }

    [JsonPropertyName("jellyfinMediaType")]
    public string? JellyfinMediaType { get; set; }

    [JsonPropertyName("productionYear")]
    public int? ProductionYear { get; set; }

    [JsonPropertyName("matchMethod")]
    public string MatchMethod { get; set; } = "None";

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    [JsonPropertyName("isManualMatch")]
    public bool IsManualMatch { get; set; }

    [JsonPropertyName("matchedSeasonNumber")]
    public int? MatchedSeasonNumber { get; set; }

    [JsonPropertyName("librarySeasonCount")]
    public int? LibrarySeasonCount { get; set; }

    [JsonPropertyName("matchDetail")]
    public string? MatchDetail { get; set; }

    [JsonPropertyName("tmdbId")]
    public string? TmdbId { get; set; }

    [JsonPropertyName("imdbId")]
    public string? ImdbId { get; set; }

    [JsonPropertyName("aniDbId")]
    public string? AniDbId { get; set; }
}

/// <summary>
/// Enriched MAL anime entry combining MAL metadata, user list status, Jellyfin library match, and request status.
/// </summary>
public class MalLibraryItemDto
{
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("englishTitle")]
    public string? EnglishTitle { get; set; }

    [JsonPropertyName("japaneseTitle")]
    public string? JapaneseTitle { get; set; }

    [JsonPropertyName("pictureUrl")]
    public string? PictureUrl { get; set; }

    [JsonPropertyName("mediaType")]
    public string? MediaType { get; set; }

    [JsonPropertyName("numEpisodes")]
    public int NumEpisodes { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("malMeanScore")]
    public double? MalMeanScore { get; set; }

    [JsonPropertyName("listStatus")]
    public string ListStatus { get; set; } = string.Empty;

    [JsonPropertyName("userScore")]
    public int UserScore { get; set; }

    [JsonPropertyName("episodesWatched")]
    public int EpisodesWatched { get; set; }

    [JsonPropertyName("listUpdatedAt")]
    public DateTime? ListUpdatedAt { get; set; }

    [JsonPropertyName("genres")]
    public List<string> Genres { get; set; } = [];

    [JsonPropertyName("nsfw")]
    public string? Nsfw { get; set; }

    [JsonPropertyName("isNsfw")]
    public bool IsNsfw { get; set; }

    [JsonPropertyName("malUrl")]
    public string MalUrl => $"https://myanimelist.net/anime/{MalId}";

    [JsonPropertyName("libraryMatch")]
    public LibraryMatchResult LibraryMatch { get; set; } = new();

    [JsonPropertyName("request")]
    public AnimeRequestDto? Request { get; set; }
}

public class MalListQueryResultDto
{
    [JsonPropertyName("malUsername")]
    public string MalUsername { get; set; } = string.Empty;

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; set; }

    [JsonPropertyName("inLibraryCount")]
    public int InLibraryCount { get; set; }

    [JsonPropertyName("missingCount")]
    public int MissingCount { get; set; }

    [JsonPropertyName("filteredCount")]
    public int FilteredCount { get; set; }

    [JsonPropertyName("nsfwCount")]
    public int NsfwCount { get; set; }

    [JsonPropertyName("statusCounts")]
    public Dictionary<string, int> StatusCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("lastSyncedUtc")]
    public DateTime? LastSyncedUtc { get; set; }

    [JsonPropertyName("items")]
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
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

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
    public AnimeRequestStatus Status { get; set; }

    [JsonPropertyName("externalProvider")]
    public string? ExternalProvider { get; set; }

    [JsonPropertyName("externalRequestId")]
    public string? ExternalRequestId { get; set; }

    [JsonPropertyName("externalTmdbId")]
    public int? ExternalTmdbId { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    [JsonPropertyName("createdAtUtc")]
    public DateTime CreatedAtUtc { get; set; }

    [JsonPropertyName("updatedAtUtc")]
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
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("englishTitle")]
    public string? EnglishTitle { get; set; }

    [JsonPropertyName("mediaType")]
    public string? MediaType { get; set; }

    [JsonPropertyName("pictureUrl")]
    public string? PictureUrl { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }
}

public class UpdateAnimeRequestStatusDto
{
    [JsonPropertyName("status")]
    public AnimeRequestStatus Status { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }
}

public class LinkAccountRequestDto
{
    [JsonPropertyName("malUsername")]
    public string MalUsername { get; set; } = string.Empty;

    [JsonPropertyName("autoSyncScores")]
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
    [JsonPropertyName("connected")]
    public bool Connected { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}

public class JellyfinLibraryFolderDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("collectionType")]
    public string? CollectionType { get; set; }

    [JsonPropertyName("looksLikeAnime")]
    public bool LooksLikeAnime { get; set; }
}

public class LibraryNotOnMalItemDto
{
    [JsonPropertyName("itemId")]
    public Guid ItemId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("originalTitle")]
    public string? OriginalTitle { get; set; }

    [JsonPropertyName("mediaType")]
    public string MediaType { get; set; } = "Series";

    [JsonPropertyName("productionYear")]
    public int? ProductionYear { get; set; }

    [JsonPropertyName("seasonCount")]
    public int? SeasonCount { get; set; }

    [JsonPropertyName("genres")]
    public List<string> Genres { get; set; } = [];

    [JsonPropertyName("isPlayed")]
    public bool IsPlayed { get; set; }

    [JsonPropertyName("jellyfinRating")]
    public double? JellyfinRating { get; set; }

    [JsonPropertyName("providerMalId")]
    public int? ProviderMalId { get; set; }

    [JsonPropertyName("imageUrl")]
    public string ImageUrl => $"/Items/{ItemId:N}/Images/Primary?maxHeight=360&quality=85";
}

public class LibraryNotOnMalQueryResultDto
{
    [JsonPropertyName("malUsername")]
    public string MalUsername { get; set; } = string.Empty;

    [JsonPropertyName("oAuthConnected")]
    public bool OAuthConnected { get; set; }

    [JsonPropertyName("totalLibraryItems")]
    public int TotalLibraryItems { get; set; }

    [JsonPropertyName("matchedOnMalCount")]
    public int MatchedOnMalCount { get; set; }

    [JsonPropertyName("notOnMalCount")]
    public int NotOnMalCount { get; set; }

    [JsonPropertyName("filteredCount")]
    public int FilteredCount { get; set; }

    [JsonPropertyName("items")]
    public List<LibraryNotOnMalItemDto> Items { get; set; } = [];
}

public class MalSearchItemDto
{
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("englishTitle")]
    public string? EnglishTitle { get; set; }

    [JsonPropertyName("pictureUrl")]
    public string? PictureUrl { get; set; }

    [JsonPropertyName("mediaType")]
    public string? MediaType { get; set; }

    [JsonPropertyName("numEpisodes")]
    public int NumEpisodes { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("meanScore")]
    public double? MeanScore { get; set; }

    [JsonPropertyName("isNsfw")]
    public bool IsNsfw { get; set; }

    [JsonPropertyName("malUrl")]
    public string MalUrl => $"https://myanimelist.net/anime/{MalId}";
}

public class AddToMalListRequestDto
{
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "plan_to_watch";

    [JsonPropertyName("score")]
    public int? Score { get; set; }
}

public class ManualMatchRecord
{
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("jellyfinItemId")]
    public Guid JellyfinItemId { get; set; }

    [JsonPropertyName("jellyfinTitle")]
    public string? JellyfinTitle { get; set; }

    [JsonPropertyName("updatedAtUtc")]
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class SetManualMatchRequestDto
{
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("jellyfinItemId")]
    public Guid JellyfinItemId { get; set; }
}

public class LibrarySearchItemDto
{
    [JsonPropertyName("itemId")]
    public Guid ItemId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("originalTitle")]
    public string? OriginalTitle { get; set; }

    [JsonPropertyName("mediaType")]
    public string MediaType { get; set; } = "Series";

    [JsonPropertyName("productionYear")]
    public int? ProductionYear { get; set; }

    [JsonPropertyName("seasonCount")]
    public int? SeasonCount { get; set; }
}
