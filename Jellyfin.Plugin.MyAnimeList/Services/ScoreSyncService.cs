using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Orchestrates two-way score synchronization between MyAnimeList and K3ntas/jellyfin-plugin-ratings
/// (plus native Jellyfin UserData.Rating).
/// </summary>
public class ScoreSyncService
{
    private readonly MalListService _malListService;
    private readonly LibraryMatcherService _libraryMatcher;
    private readonly IRatingsPluginBridge _ratingsBridge;
    private readonly UserAccountRepository _accountRepository;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly ILogger<ScoreSyncService> _logger;

    public ScoreSyncService(
        MalListService malListService,
        LibraryMatcherService libraryMatcher,
        IRatingsPluginBridge ratingsBridge,
        UserAccountRepository accountRepository,
        ILogger<ScoreSyncService> logger)
        : this(
            malListService,
            libraryMatcher,
            ratingsBridge,
            accountRepository,
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            logger)
    {
    }

    public ScoreSyncService(
        MalListService malListService,
        LibraryMatcherService libraryMatcher,
        IRatingsPluginBridge ratingsBridge,
        UserAccountRepository accountRepository,
        Func<PluginConfiguration> configProvider,
        ILogger<ScoreSyncService> logger)
    {
        _malListService = malListService;
        _libraryMatcher = libraryMatcher;
        _ratingsBridge = ratingsBridge;
        _accountRepository = accountRepository;
        _configProvider = configProvider;
        _logger = logger;
    }

    public ScoreSyncStatusDto GetStatus()
    {
        var cfg = _configProvider();
        return new ScoreSyncStatusDto
        {
            Enabled = cfg.EnableScoreSync,
            RatingsPluginDetected = _ratingsBridge.IsRatingsPluginDetected,
            RatingsPluginMode = _ratingsBridge.ActiveMode,
            Direction = cfg.ScoreSyncDirection,
            ConflictStrategy = cfg.ScoreConflictStrategy,
            SyncWithRatingsPlugin = cfg.SyncWithRatingsPlugin,
            MirrorToNativeJellyfinRating = cfg.MirrorToNativeJellyfinRating,
        };
    }

    public async Task<ScoreSyncSummaryDto> SyncUserAsync(
        Guid jellyfinUserId,
        bool dryRun = false,
        ScoreSyncDirection? directionOverride = null,
        ScoreConflictStrategy? conflictStrategyOverride = null,
        IReadOnlyList<LibraryItemCandidate>? libraryCandidatesOverride = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = _configProvider();
        var direction = directionOverride ?? cfg.ScoreSyncDirection;
        var conflictStrategy = conflictStrategyOverride ?? cfg.ScoreConflictStrategy;

        var accountStatus = _malListService.GetAccountStatus(jellyfinUserId);
        if (!accountStatus.IsLinked)
        {
            throw new InvalidOperationException("No MyAnimeList account is linked for this Jellyfin user.");
        }

        var entries = await _malListService.GetAnimeListForUserAsync(jellyfinUserId, forceRefresh: true, cancellationToken)
            .ConfigureAwait(false);
        var candidates = libraryCandidatesOverride ?? _libraryMatcher.GetLibraryCandidates(jellyfinUserId);
        var matchMap = _libraryMatcher.MatchEntries(entries, candidates);

        var summary = new ScoreSyncSummaryDto
        {
            JellyfinUserId = jellyfinUserId,
            MalUsername = accountStatus.MalUsername,
            DryRun = dryRun,
            Direction = direction,
            ConflictStrategy = conflictStrategy,
            RatingsPluginDetected = _ratingsBridge.IsRatingsPluginDetected,
            RatingsPluginMode = _ratingsBridge.ActiveMode,
        };

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!matchMap.TryGetValue(entry.Node.Id, out var match) || !match.IsInLibrary || !match.JellyfinItemId.HasValue)
            {
                continue;
            }

            summary.MatchedItemsCount++;

            var malScore = entry.ListStatus?.Score ?? 0;
            var malUpdatedAt = entry.ListStatus?.UpdatedAt?.ToUniversalTime();
            var jfRecord = _ratingsBridge.GetUserRating(jellyfinUserId, match);

            var (action, targetScore, reason) = ResolveSyncAction(
                malScore,
                malUpdatedAt,
                jfRecord?.Rating,
                jfRecord?.UpdatedAtUtc,
                direction,
                conflictStrategy,
                accountStatus.OAuthConnected);

            var itemResult = new ScoreSyncItemResultDto
            {
                MalId = entry.Node.Id,
                Title = entry.Node.Title,
                JellyfinItemId = match.JellyfinItemId.Value,
                JellyfinTitle = match.JellyfinTitle,
                MalScore = malScore,
                MalUpdatedAtUtc = malUpdatedAt,
                JellyfinScore = jfRecord?.Rating,
                JellyfinUpdatedAtUtc = jfRecord?.UpdatedAtUtc,
                Action = action,
                TargetScore = targetScore,
                Message = reason,
            };

            if (!dryRun && targetScore.HasValue)
            {
                try
                {
                    if (action == ScoreSyncActionType.PushToJellyfin)
                    {
                        await _ratingsBridge.SetUserRatingAsync(
                            jellyfinUserId,
                            match,
                            targetScore.Value,
                            malUpdatedAt,
                            cancellationToken).ConfigureAwait(false);
                    }
                    else if (action == ScoreSyncActionType.PushToMal)
                    {
                        await _malListService.UpdateScoreAsync(
                            jellyfinUserId,
                            entry.Node.Id,
                            targetScore.Value,
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Score sync error for MAL {MalId} / user {UserId}", entry.Node.Id, jellyfinUserId);
                    itemResult.Action = ScoreSyncActionType.Error;
                    itemResult.Message = $"Sync failed: {ex.Message}";
                }
            }

            switch (itemResult.Action)
            {
                case ScoreSyncActionType.PushToJellyfin:
                    summary.PushedToJellyfinCount++;
                    break;
                case ScoreSyncActionType.PushToMal:
                    summary.PushedToMalCount++;
                    break;
                case ScoreSyncActionType.NoChange:
                    summary.UnchangedCount++;
                    break;
                case ScoreSyncActionType.SkippedNoOAuth:
                    summary.SkippedCount++;
                    break;
                case ScoreSyncActionType.Error:
                    summary.ErrorCount++;
                    break;
            }

            if (itemResult.Action != ScoreSyncActionType.NoChange)
            {
                summary.Items.Add(itemResult);
            }
        }

        return summary;
    }

    public async Task<List<ScoreSyncSummaryDto>> SyncAllUsersAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = _configProvider();
        if (!cfg.EnableScoreSync)
        {
            return [];
        }

        var accounts = _accountRepository.GetAllAccounts()
            .Where(a => a.AutoSyncScores && (!string.IsNullOrWhiteSpace(a.MalUsername) || a.HasOAuthToken))
            .ToList();

        var results = new List<ScoreSyncSummaryDto>(accounts.Count);
        for (var i = 0; i < accounts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var account = accounts[i];
            try
            {
                var result = await SyncUserAsync(account.JellyfinUserId, dryRun: false, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                results.Add(result);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Scheduled MAL score sync failed for user {UserId}", account.JellyfinUserId);
            }

            progress?.Report(((double)(i + 1) / accounts.Count) * 100.0);
        }

        return results;
    }

    /// <summary>
    /// Pure deterministic conflict-resolution logic for a single matched anime.
    /// </summary>
    public static (ScoreSyncActionType Action, int? TargetScore, string Message) ResolveSyncAction(
        int malScore,
        DateTime? malUpdatedAtUtc,
        double? jellyfinScore,
        DateTime? jellyfinUpdatedAtUtc,
        ScoreSyncDirection direction,
        ScoreConflictStrategy conflictStrategy,
        bool hasOAuth)
    {
        var hasMal = malScore is >= 1 and <= 10;
        var hasJf = jellyfinScore is > 0;
        var roundedJf = hasJf
            ? Math.Clamp((int)Math.Round(jellyfinScore!.Value, MidpointRounding.AwayFromZero), 1, 10)
            : 0;

        if (!hasMal && !hasJf)
        {
            return (ScoreSyncActionType.NoChange, null, "Unrated on both MAL and Jellyfin.");
        }

        if (hasMal && hasJf && malScore == roundedJf)
        {
            return (ScoreSyncActionType.NoChange, null, $"Scores already match ({malScore}/10).");
        }

        if (direction == ScoreSyncDirection.MalToJellyfin)
        {
            return hasMal
                ? (ScoreSyncActionType.PushToJellyfin, malScore, $"MAL ({malScore}) -> Jellyfin.")
                : (ScoreSyncActionType.NoChange, null, "No MAL score to import.");
        }

        if (direction == ScoreSyncDirection.JellyfinToMal)
        {
            if (!hasJf)
            {
                return (ScoreSyncActionType.NoChange, null, "No Jellyfin rating to export.");
            }

            return hasOAuth
                ? (ScoreSyncActionType.PushToMal, roundedJf, $"Jellyfin ({jellyfinScore:0.#} -> {roundedJf}) -> MAL.")
                : (ScoreSyncActionType.SkippedNoOAuth, null, "Connect MAL via OAuth 2.0 to push scores to MAL.");
        }

        // Bidirectional
        if (hasMal && !hasJf)
        {
            return (ScoreSyncActionType.PushToJellyfin, malScore, $"Import MAL score ({malScore}) into Jellyfin.");
        }

        if (!hasMal && hasJf)
        {
            return hasOAuth
                ? (ScoreSyncActionType.PushToMal, roundedJf, $"Export Jellyfin rating ({jellyfinScore:0.#} -> {roundedJf}) to MAL.")
                : (ScoreSyncActionType.SkippedNoOAuth, null, "Connect MAL via OAuth 2.0 to push Jellyfin ratings to MAL.");
        }

        // Both rated and different -> apply conflict strategy
        return conflictStrategy switch
        {
            ScoreConflictStrategy.PreferMal =>
                (ScoreSyncActionType.PushToJellyfin, malScore, $"Conflict resolved in favor of MAL ({malScore} over {jellyfinScore:0.#})."),

            ScoreConflictStrategy.PreferJellyfin => hasOAuth
                ? (ScoreSyncActionType.PushToMal, roundedJf, $"Conflict resolved in favor of Jellyfin ({roundedJf} over {malScore}).")
                : (ScoreSyncActionType.SkippedNoOAuth, null, "Conflict prefers Jellyfin, but OAuth 2.0 is required to update MAL."),

            _ => ResolveByTimestamp(malScore, malUpdatedAtUtc, jellyfinScore!.Value, roundedJf, jellyfinUpdatedAtUtc, hasOAuth),
        };
    }

    private static (ScoreSyncActionType Action, int? TargetScore, string Message) ResolveByTimestamp(
        int malScore,
        DateTime? malUpdatedAtUtc,
        double rawJfScore,
        int roundedJf,
        DateTime? jfUpdatedAtUtc,
        bool hasOAuth)
    {
        if (jfUpdatedAtUtc.HasValue && (!malUpdatedAtUtc.HasValue || jfUpdatedAtUtc.Value > malUpdatedAtUtc.Value))
        {
            return hasOAuth
                ? (ScoreSyncActionType.PushToMal, roundedJf, $"Jellyfin rating ({rawJfScore:0.#}) is newer than MAL ({malScore}).")
                : (ScoreSyncActionType.SkippedNoOAuth, null, "Jellyfin rating is newer, but OAuth 2.0 is required to update MAL.");
        }

        return (ScoreSyncActionType.PushToJellyfin, malScore, $"MAL score ({malScore}) is newer than Jellyfin ({rawJfScore:0.#}).");
    }
}
