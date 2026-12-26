using Jellyfin.Plugin.MyAnimeList.Models;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Pure filtering, NSFW classification, sorting, and facet counting for MAL anime lists.
/// </summary>
public static class MalListFilterHelper
{
    private static readonly HashSet<string> NsfwGenreNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Hentai",
    };

    /// <summary>
    /// Classifies only explicit Hentai (MAL rating "rx", nsfw "black", or genre "Hentai") as NSFW.
    /// Violent or mature action anime (MAL nsfw "gray", rating "r" / "r+") are intentionally NOT treated as NSFW.
    /// </summary>
    public static bool IsNsfwAnime(string? nsfwTag, IEnumerable<string>? genres, string? rating = null)
    {
        if (!string.IsNullOrWhiteSpace(rating)
            && string.Equals(rating.Trim(), "rx", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(nsfwTag)
            && string.Equals(nsfwTag.Trim(), "black", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (genres != null && genres.Any(g => NsfwGenreNames.Contains(g)))
        {
            return true;
        }

        return false;
    }

    public static Dictionary<string, int> ComputeStatusCounts(IEnumerable<MalLibraryItemDto> items)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["watching"] = 0,
            ["plan_to_watch"] = 0,
            ["completed"] = 0,
            ["on_hold"] = 0,
            ["dropped"] = 0,
        };

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.ListStatus))
            {
                continue;
            }

            counts[item.ListStatus] = counts.TryGetValue(item.ListStatus, out var c) ? c + 1 : 1;
        }

        return counts;
    }

    public static List<MalLibraryItemDto> ApplyFiltersAndSort(
        IEnumerable<MalLibraryItemDto> source,
        string? libraryFilter = null,
        bool hideInLibrary = false,
        bool onlyInLibrary = false,
        string? status = null,
        string? mediaType = null,
        string? nsfwFilter = "hide",
        string? search = null,
        string? sort = "updated_desc")
    {
        IEnumerable<MalLibraryItemDto> query = source;

        // 1. Library presence filter (libraryFilter takes precedence over legacy boolean flags)
        var effectiveLibFilter = !string.IsNullOrWhiteSpace(libraryFilter)
            ? libraryFilter.Trim().ToLowerInvariant()
            : (hideInLibrary ? "hide_in_library" : (onlyInLibrary ? "hide_not_in_library" : "all"));

        query = effectiveLibFilter switch
        {
            "hide_in_library" or "missing" => query.Where(i => !i.LibraryMatch.IsInLibrary),
            "hide_not_in_library" or "in_library" or "only_in_library" => query.Where(i => i.LibraryMatch.IsInLibrary),
            _ => query,
        };

        // 2. MAL list status filter (supports single or comma-separated values)
        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            var allowedStatuses = status
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (allowedStatuses.Count > 0 && !allowedStatuses.Contains("all"))
            {
                query = query.Where(i => allowedStatuses.Contains(i.ListStatus));
            }
        }

        // 3. NSFW filter: hide | all | only
        var effectiveNsfw = string.IsNullOrWhiteSpace(nsfwFilter)
            ? "hide"
            : nsfwFilter.Trim().ToLowerInvariant();

        query = effectiveNsfw switch
        {
            "hide" or "sfw" => query.Where(i => !i.IsNsfw),
            "only" or "only_nsfw" or "nsfw" => query.Where(i => i.IsNsfw),
            _ => query,
        };

        // 4. Media type filter
        if (!string.IsNullOrWhiteSpace(mediaType) && !string.Equals(mediaType.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            var mt = mediaType.Trim();
            query = query.Where(i => string.Equals(i.MediaType, mt, StringComparison.OrdinalIgnoreCase));
        }

        // 5. Title search
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(i =>
                i.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (i.EnglishTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || (i.JapaneseTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        // 6. Sorting
        query = (sort ?? "updated_desc").ToLowerInvariant() switch
        {
            "title_asc" => query.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase),
            "title_desc" => query.OrderByDescending(i => i.Title, StringComparer.OrdinalIgnoreCase),
            "score_desc" => query.OrderByDescending(i => i.UserScore).ThenByDescending(i => i.MalMeanScore ?? 0),
            "score_asc" => query.OrderBy(i => i.UserScore).ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase),
            "mean_desc" => query.OrderByDescending(i => i.MalMeanScore ?? 0),
            "year_desc" => query.OrderByDescending(i => i.Year ?? 0),
            _ => query.OrderByDescending(i => i.ListUpdatedAt ?? DateTime.MinValue),
        };

        return query.ToList();
    }
}
