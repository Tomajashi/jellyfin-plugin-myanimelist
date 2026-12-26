using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MyAnimeList.Models;

/// <summary>
/// Response payload from GET /v2/users/{user_name}/animelist.
/// </summary>
public class MalAnimeListResponse
{
    [JsonPropertyName("data")]
    public List<MalAnimeListEntry> Data { get; set; } = [];

    [JsonPropertyName("paging")]
    public MalPaging? Paging { get; set; }
}

public class MalPaging
{
    [JsonPropertyName("previous")]
    public string? Previous { get; set; }

    [JsonPropertyName("next")]
    public string? Next { get; set; }
}

public class MalAnimeListEntry
{
    [JsonPropertyName("node")]
    public MalAnimeNode Node { get; set; } = new();

    [JsonPropertyName("list_status")]
    public MalListStatus? ListStatus { get; set; }
}

public class MalAnimeNode
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("main_picture")]
    public MalPicture? MainPicture { get; set; }

    [JsonPropertyName("alternative_titles")]
    public MalAlternativeTitles? AlternativeTitles { get; set; }

    [JsonPropertyName("start_date")]
    public string? StartDate { get; set; }

    [JsonPropertyName("end_date")]
    public string? EndDate { get; set; }

    [JsonPropertyName("synopsis")]
    public string? Synopsis { get; set; }

    [JsonPropertyName("mean")]
    public double? Mean { get; set; }

    [JsonPropertyName("media_type")]
    public string? MediaType { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("num_episodes")]
    public int NumEpisodes { get; set; }

    [JsonPropertyName("start_season")]
    public MalStartSeason? StartSeason { get; set; }

    [JsonPropertyName("genres")]
    public List<MalGenre> Genres { get; set; } = [];

    [JsonPropertyName("nsfw")]
    public string? Nsfw { get; set; }

    [JsonPropertyName("rating")]
    public string? Rating { get; set; }
}

public class MalPicture
{
    [JsonPropertyName("medium")]
    public string? Medium { get; set; }

    [JsonPropertyName("large")]
    public string? Large { get; set; }
}

public class MalAlternativeTitles
{
    [JsonPropertyName("synonyms")]
    public List<string> Synonyms { get; set; } = [];

    [JsonPropertyName("en")]
    public string? En { get; set; }

    [JsonPropertyName("ja")]
    public string? Ja { get; set; }
}

public class MalListStatus
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public int Score { get; set; }

    [JsonPropertyName("num_episodes_watched")]
    public int NumEpisodesWatched { get; set; }

    [JsonPropertyName("is_rewatching")]
    public bool IsRewatching { get; set; }

    [JsonPropertyName("updated_at")]
    public DateTime? UpdatedAt { get; set; }
}

public class MalStartSeason
{
    [JsonPropertyName("year")]
    public int Year { get; set; }

    [JsonPropertyName("season")]
    public string? Season { get; set; }
}

public class MalGenre
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

public class MalOAuthTokenResponse
{
    [JsonPropertyName("token_type")]
    public string TokenType { get; set; } = string.Empty;

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }

    [JsonPropertyName("access_token")]
    public string AccessToken { get; set; } = string.Empty;

    [JsonPropertyName("refresh_token")]
    public string RefreshToken { get; set; } = string.Empty;
}

public class MalUserProfile
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("picture")]
    public string? Picture { get; set; }
}

/// <summary>
/// Persisted link between a Jellyfin user and their MyAnimeList account.
/// </summary>
public class UserMalAccount
{
    [JsonPropertyName("jellyfinUserId")]
    public Guid JellyfinUserId { get; set; }

    [JsonPropertyName("malUsername")]
    public string MalUsername { get; set; } = string.Empty;

    [JsonPropertyName("malUserId")]
    public int? MalUserId { get; set; }

    [JsonPropertyName("accessToken")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("refreshToken")]
    public string? RefreshToken { get; set; }

    [JsonPropertyName("tokenExpiresAtUtc")]
    public DateTime? TokenExpiresAtUtc { get; set; }

    [JsonPropertyName("autoSyncScores")]
    public bool AutoSyncScores { get; set; } = true;

    [JsonPropertyName("lastSyncedUtc")]
    public DateTime? LastSyncedUtc { get; set; }

    [JsonIgnore]
    public bool HasOAuthToken => !string.IsNullOrWhiteSpace(AccessToken);
}

/// <summary>
/// Safe view of a linked account without exposing OAuth tokens to API callers.
/// </summary>
public class UserMalAccountStatusDto
{
    [JsonPropertyName("jellyfinUserId")]
    public Guid JellyfinUserId { get; set; }

    [JsonPropertyName("malUsername")]
    public string MalUsername { get; set; } = string.Empty;

    [JsonPropertyName("isLinked")]
    public bool IsLinked { get; set; }

    [JsonPropertyName("oAuthConnected")]
    public bool OAuthConnected { get; set; }

    [JsonPropertyName("autoSyncScores")]
    public bool AutoSyncScores { get; set; }

    [JsonPropertyName("clientIdConfigured")]
    public bool ClientIdConfigured { get; set; }

    [JsonPropertyName("lastSyncedUtc")]
    public DateTime? LastSyncedUtc { get; set; }
}

public class OAuthStartResult
{
    [JsonPropertyName("authorizeUrl")]
    public string AuthorizeUrl { get; set; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;
}
