using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class ListFilteringTests
{
    private static List<MalLibraryItemDto> CreateSampleItems() =>
    [
        new()
        {
            MalId = 1,
            Title = "Frieren",
            ListStatus = "watching",
            MediaType = "tv",
            IsNsfw = false,
            Nsfw = "white",
            LibraryMatch = new LibraryMatchResult { IsInLibrary = true },
        },
        new()
        {
            MalId = 2,
            Title = "Dandadan",
            ListStatus = "plan_to_watch",
            MediaType = "tv",
            IsNsfw = false,
            Nsfw = "white",
            LibraryMatch = new LibraryMatchResult { IsInLibrary = false },
        },
        new()
        {
            MalId = 3,
            Title = "Dropped Show",
            ListStatus = "dropped",
            MediaType = "tv",
            IsNsfw = false,
            Nsfw = "white",
            LibraryMatch = new LibraryMatchResult { IsInLibrary = false },
        },
        new()
        {
            MalId = 4,
            Title = "NSFW Ecchi Title",
            ListStatus = "plan_to_watch",
            MediaType = "ova",
            IsNsfw = true,
            Nsfw = "gray",
            LibraryMatch = new LibraryMatchResult { IsInLibrary = false },
        },
        new()
        {
            MalId = 5,
            Title = "NSFW In Library",
            ListStatus = "completed",
            MediaType = "movie",
            IsNsfw = true,
            Nsfw = "black",
            LibraryMatch = new LibraryMatchResult { IsInLibrary = true },
        },
    ];

    [Fact]
    public void ApplyFilters_LibraryVisibility_HideInLibraryAndHideNotInLibrary()
    {
        var items = CreateSampleItems();

        var hideInLib = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "hide_in_library", nsfwFilter: "all");
        Assert.Equal([2, 3, 4], hideInLib.Select(i => i.MalId).OrderBy(x => x).ToArray());

        var hideNotInLib = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "hide_not_in_library", nsfwFilter: "all");
        Assert.Equal([1, 5], hideNotInLib.Select(i => i.MalId).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void ApplyFilters_MalStatus_PlanToWatchAndDroppedAndMultiStatus()
    {
        var items = CreateSampleItems();

        var ptw = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "all", status: "plan_to_watch", nsfwFilter: "hide");
        Assert.Equal([2], ptw.Select(i => i.MalId).ToArray());

        var dropped = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "all", status: "dropped", nsfwFilter: "hide");
        Assert.Equal([3], dropped.Select(i => i.MalId).ToArray());

        var multi = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "all", status: "watching,dropped", nsfwFilter: "hide");
        Assert.Equal([1, 3], multi.Select(i => i.MalId).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void ApplyFilters_Nsfw_HideAllAndOnly()
    {
        var items = CreateSampleItems();

        var hideNsfw = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "all", nsfwFilter: "hide");
        Assert.Equal([1, 2, 3], hideNsfw.Select(i => i.MalId).OrderBy(x => x).ToArray());

        var onlyNsfw = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "all", nsfwFilter: "only");
        Assert.Equal([4, 5], onlyNsfw.Select(i => i.MalId).OrderBy(x => x).ToArray());

        var allNsfw = MalListFilterHelper.ApplyFiltersAndSort(items, libraryFilter: "all", nsfwFilter: "all");
        Assert.Equal(5, allNsfw.Count);
    }

    [Fact]
    public void IsNsfwAnime_DetectsGrayBlackAndGenres()
    {
        Assert.False(MalListFilterHelper.IsNsfwAnime("white", ["Action", "Fantasy"]));
        Assert.True(MalListFilterHelper.IsNsfwAnime("gray", ["Comedy"]));
        Assert.True(MalListFilterHelper.IsNsfwAnime("black", []));
        Assert.True(MalListFilterHelper.IsNsfwAnime("white", ["Hentai"]));
        Assert.True(MalListFilterHelper.IsNsfwAnime(null, ["Erotica"]));
    }

    [Fact]
    public void ComputeStatusCounts_CountsAllStandardMalStatuses()
    {
        var counts = MalListFilterHelper.ComputeStatusCounts(CreateSampleItems());
        Assert.Equal(1, counts["watching"]);
        Assert.Equal(2, counts["plan_to_watch"]);
        Assert.Equal(1, counts["completed"]);
        Assert.Equal(0, counts["on_hold"]);
        Assert.Equal(1, counts["dropped"]);
    }
}
