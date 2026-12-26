using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class ManualMatchTests
{
    [Fact]
    public void ManualMatchRepository_PersistsReloadsAndRemovesOverrides()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mal-manual-matches-{Guid.NewGuid():N}.json");
        try
        {
            var itemId = Guid.NewGuid();
            var repo = new ManualMatchRepository(tempFile, NullLogger<ManualMatchRepository>.Instance);
            repo.SetMatch(12345, itemId, "Custom Local Anime Title");

            // Reload from disk to verify persistence
            var reloaded = new ManualMatchRepository(tempFile, NullLogger<ManualMatchRepository>.Instance);
            var map = reloaded.GetMap();
            Assert.Single(map);
            Assert.Equal(itemId, map[12345]);

            Assert.True(reloaded.RemoveMatch(12345));
            Assert.Empty(reloaded.GetMap());
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void LibraryMatcher_AppliesManualOverrideBeforeAutoMatchAndExcludesFromNotOnMal()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mal-manual-matcher-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new ManualMatchRepository(tempFile, NullLogger<ManualMatchRepository>.Instance);
            var weirdLibraryItemId = Guid.NewGuid();

            // Completely unrecognizable local title in Jellyfin
            var library = new List<LibraryItemCandidate>
            {
                new()
                {
                    ItemId = weirdLibraryItemId,
                    Name = "Totally Different Local Folder Name",
                    MediaType = "Series",
                    ProductionYear = 2020,
                },
            };

            var malEntries = new List<MalAnimeListEntry>
            {
                new()
                {
                    Node = new MalAnimeNode
                    {
                        Id = 55555,
                        Title = "Some Obscure Japanese Title",
                        MediaType = "tv",
                    },
                },
            };

            var matcher = new LibraryMatcherService(
                libraryManager: null!,
                userManager: null!,
                () => new PluginConfiguration { LibraryMatchConfidenceThreshold = 0.85 },
                repo);

            // Before manual override: not matched, appears in LibraryNotOnMal
            var before = matcher.MatchEntries(malEntries, library);
            Assert.False(before[55555].IsInLibrary);
            Assert.Single(matcher.FindLibraryItemsNotInMal(malEntries, library));

            // Save manual override
            repo.SetMatch(55555, weirdLibraryItemId, "Totally Different Local Folder Name");

            // After manual override: matched with confidence 1.0, IsManualMatch = true, excluded from LibraryNotOnMal
            var after = matcher.MatchEntries(malEntries, library);
            Assert.True(after[55555].IsInLibrary);
            Assert.True(after[55555].IsManualMatch);
            Assert.Equal("ManualMatch", after[55555].MatchMethod);
            Assert.Equal(weirdLibraryItemId, after[55555].JellyfinItemId);
            Assert.Equal(1.0, after[55555].Confidence);

            Assert.Empty(matcher.FindLibraryItemsNotInMal(malEntries, library));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
