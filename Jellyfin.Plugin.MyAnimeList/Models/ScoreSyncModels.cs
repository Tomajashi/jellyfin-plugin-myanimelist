using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MyAnimeList.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScoreSyncDirection
{
    Bidirectional,
    MalToJellyfin,
    JellyfinToMal,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScoreConflictStrategy
{
    PreferNewest,
    PreferMal,
    PreferJellyfin,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScoreSyncActionType
{
    NoChange,
    PushToJellyfin,
    PushToMal,
    SkippedNoOAuth,
    Error,
}

public class JellyfinRatingRecord
{
    public Guid ItemId { get; set; }

    public double Rating { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public string Source { get; set; } = "Unknown";
}

public class ScoreSyncItemResultDto
{
    [JsonPropertyName("malId")]
    public int MalId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("jellyfinItemId")]
    public Guid JellyfinItemId { get; set; }

    [JsonPropertyName("jellyfinTitle")]
    public string? JellyfinTitle { get; set; }

    [JsonPropertyName("malScore")]
    public int MalScore { get; set; }

    [JsonPropertyName("malUpdatedAtUtc")]
    public DateTime? MalUpdatedAtUtc { get; set; }

    [JsonPropertyName("jellyfinScore")]
    public double? JellyfinScore { get; set; }

    [JsonPropertyName("jellyfinUpdatedAtUtc")]
    public DateTime? JellyfinUpdatedAtUtc { get; set; }

    [JsonPropertyName("action")]
    public ScoreSyncActionType Action { get; set; }

    [JsonPropertyName("targetScore")]
    public int? TargetScore { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}

public class ScoreSyncSummaryDto
{
    [JsonPropertyName("jellyfinUserId")]
    public Guid JellyfinUserId { get; set; }

    [JsonPropertyName("malUsername")]
    public string MalUsername { get; set; } = string.Empty;

    [JsonPropertyName("dryRun")]
    public bool DryRun { get; set; }

    [JsonPropertyName("direction")]
    public ScoreSyncDirection Direction { get; set; }

    [JsonPropertyName("conflictStrategy")]
    public ScoreConflictStrategy ConflictStrategy { get; set; }

    [JsonPropertyName("ratingsPluginDetected")]
    public bool RatingsPluginDetected { get; set; }

    [JsonPropertyName("ratingsPluginMode")]
    public string RatingsPluginMode { get; set; } = "None";

    [JsonPropertyName("matchedItemsCount")]
    public int MatchedItemsCount { get; set; }

    [JsonPropertyName("pushedToJellyfinCount")]
    public int PushedToJellyfinCount { get; set; }

    [JsonPropertyName("pushedToMalCount")]
    public int PushedToMalCount { get; set; }

    [JsonPropertyName("unchangedCount")]
    public int UnchangedCount { get; set; }

    [JsonPropertyName("skippedCount")]
    public int SkippedCount { get; set; }

    [JsonPropertyName("errorCount")]
    public int ErrorCount { get; set; }

    [JsonPropertyName("items")]
    public List<ScoreSyncItemResultDto> Items { get; set; } = [];
}

public class ScoreSyncRequestDto
{
    [JsonPropertyName("dryRun")]
    public bool DryRun { get; set; }

    [JsonPropertyName("direction")]
    public ScoreSyncDirection? Direction { get; set; }

    [JsonPropertyName("conflictStrategy")]
    public ScoreConflictStrategy? ConflictStrategy { get; set; }
}

public class ScoreSyncStatusDto
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("ratingsPluginDetected")]
    public bool RatingsPluginDetected { get; set; }

    [JsonPropertyName("ratingsPluginMode")]
    public string RatingsPluginMode { get; set; } = "None";

    [JsonPropertyName("direction")]
    public ScoreSyncDirection Direction { get; set; }

    [JsonPropertyName("conflictStrategy")]
    public ScoreConflictStrategy ConflictStrategy { get; set; }

    [JsonPropertyName("syncWithRatingsPlugin")]
    public bool SyncWithRatingsPlugin { get; set; }

    [JsonPropertyName("mirrorToNativeJellyfinRating")]
    public bool MirrorToNativeJellyfinRating { get; set; }
}
