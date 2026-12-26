using Jellyfin.Plugin.MyAnimeList.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MyAnimeList.Tasks;

/// <summary>
/// Jellyfin scheduled task for periodic MyAnimeList and Ratings plugin score synchronization.
/// </summary>
public class ScoreSyncScheduledTask : IScheduledTask
{
    private readonly ScoreSyncService _scoreSyncService;

    public ScoreSyncScheduledTask(ScoreSyncService scoreSyncService)
    {
        _scoreSyncService = scoreSyncService;
    }

    public string Name => "Sync MyAnimeList & Ratings Scores";

    public string Key => "MyAnimeListScoreSync";

    public string Description =>
        "Synchronizes anime scores between linked MyAnimeList accounts, K3ntas/jellyfin-plugin-ratings, and Jellyfin native user ratings.";

    public string Category => "MyAnimeList";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(0);
        await _scoreSyncService.SyncAllUsersAsync(progress, cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.DailyTrigger,
                TimeOfDayTicks = TimeSpan.FromHours(3).Ticks,
            }
        ];
    }
}
