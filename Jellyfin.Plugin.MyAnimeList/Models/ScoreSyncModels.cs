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
    public int MalId { get; set; }

    public string Title { get; set; } = string.Empty;

    public Guid JellyfinItemId { get; set; }

    public string? JellyfinTitle { get; set; }

    public int MalScore { get; set; }

    public DateTime? MalUpdatedAtUtc { get; set; }

    public double? JellyfinScore { get; set; }

    public DateTime? JellyfinUpdatedAtUtc { get; set; }

    public ScoreSyncActionType Action { get; set; }

    public int? TargetScore { get; set; }

    public string Message { get; set; } = string.Empty;
}

public class ScoreSyncSummaryDto
{
    public Guid JellyfinUserId { get; set; }

    public string MalUsername { get; set; } = string.Empty;

    public bool DryRun { get; set; }

    public ScoreSyncDirection Direction { get; set; }

    public ScoreConflictStrategy ConflictStrategy { get; set; }

    public bool RatingsPluginDetected { get; set; }

    public string RatingsPluginMode { get; set; } = "None";

    public int MatchedItemsCount { get; set; }

    public int PushedToJellyfinCount { get; set; }

    public int PushedToMalCount { get; set; }

    public int UnchangedCount { get; set; }

    public int SkippedCount { get; set; }

    public int ErrorCount { get; set; }

    public List<ScoreSyncItemResultDto> Items { get; set; } = [];
}

public class ScoreSyncRequestDto
{
    public bool DryRun { get; set; }

    public ScoreSyncDirection? Direction { get; set; }

    public ScoreConflictStrategy? ConflictStrategy { get; set; }
}

public class ScoreSyncStatusDto
{
    public bool Enabled { get; set; }

    public bool RatingsPluginDetected { get; set; }

    public string RatingsPluginMode { get; set; } = "None";

    public ScoreSyncDirection Direction { get; set; }

    public ScoreConflictStrategy ConflictStrategy { get; set; }

    public bool SyncWithRatingsPlugin { get; set; }

    public bool MirrorToNativeJellyfinRating { get; set; }
}
