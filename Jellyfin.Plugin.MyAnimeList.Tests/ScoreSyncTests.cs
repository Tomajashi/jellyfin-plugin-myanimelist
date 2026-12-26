using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class ScoreSyncTests
{
    [Fact]
    public void ResolveSyncAction_HandlesDirectionsConflictsAndMissingOAuth()
    {
        var older = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        // Matching after rounding (8.4 -> 8) => NoChange
        var same = ScoreSyncService.ResolveSyncAction(8, newer, 8.4, older, ScoreSyncDirection.Bidirectional, ScoreConflictStrategy.PreferNewest, true);
        Assert.Equal(ScoreSyncActionType.NoChange, same.Action);

        // PreferNewest: Jellyfin newer (8.6 -> 9) pushes to MAL
        var jfNewer = ScoreSyncService.ResolveSyncAction(7, older, 8.6, newer, ScoreSyncDirection.Bidirectional, ScoreConflictStrategy.PreferNewest, true);
        Assert.Equal(ScoreSyncActionType.PushToMal, jfNewer.Action);
        Assert.Equal(9, jfNewer.TargetScore);

        // PreferNewest without OAuth => SkippedNoOAuth
        var noOAuth = ScoreSyncService.ResolveSyncAction(7, older, 9.0, newer, ScoreSyncDirection.Bidirectional, ScoreConflictStrategy.PreferNewest, false);
        Assert.Equal(ScoreSyncActionType.SkippedNoOAuth, noOAuth.Action);

        // PreferMal pushes MAL to Jellyfin even if Jellyfin is newer
        var preferMal = ScoreSyncService.ResolveSyncAction(10, older, 7.0, newer, ScoreSyncDirection.Bidirectional, ScoreConflictStrategy.PreferMal, true);
        Assert.Equal(ScoreSyncActionType.PushToJellyfin, preferMal.Action);
        Assert.Equal(10, preferMal.TargetScore);

        // MalToJellyfin only imports from MAL
        var malOnly = ScoreSyncService.ResolveSyncAction(0, null, 9.0, newer, ScoreSyncDirection.MalToJellyfin, ScoreConflictStrategy.PreferNewest, true);
        Assert.Equal(ScoreSyncActionType.NoChange, malOnly.Action);
    }

    [Fact]
    public async Task RatingsPluginBridge_ReadsAndWritesK3ntasRatingsJsonPreservingReviews()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"jf-ratings-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var ratingsFile = Path.Combine(tempDir, "ratings.json");

        try
        {
            var userId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var initialJson = $$"""
            [
              {
                "id": "{{Guid.NewGuid()}}",
                "userId": "{{userId}}",
                "itemId": "{{itemId}}",
                "tmdbId": "209867",
                "rating": 8.5,
                "reviewText": "Amazing fantasy anime!",
                "title": "Frieren: Beyond Journey's End",
                "year": 2023,
                "mediaType": "Series",
                "isExternal": false,
                "createdAt": "2026-01-10T12:00:00Z",
                "updatedAt": "2026-01-10T12:00:00Z"
              }
            ]
            """;
            await File.WriteAllTextAsync(ratingsFile, initialJson);

            var config = new PluginConfiguration
            {
                SyncWithRatingsPlugin = true,
                MirrorToNativeJellyfinRating = false,
            };

            var bridge = new RatingsPluginBridge(
                serviceProvider: null,
                ratingsJsonPath: ratingsFile,
                libraryManager: null,
                userManager: null,
                userDataManager: null,
                () => config,
                NullLogger<RatingsPluginBridge>.Instance);

            Assert.True(bridge.IsRatingsPluginDetected);
            Assert.Equal("RatingsPluginFile", bridge.ActiveMode);

            var match = new LibraryMatchResult
            {
                IsInLibrary = true,
                JellyfinItemId = itemId,
                JellyfinTitle = "Frieren: Beyond Journey's End",
                JellyfinMediaType = "Series",
                ProductionYear = 2023,
                TmdbId = "209867",
            };

            var existing = bridge.GetUserRating(userId, match);
            Assert.NotNull(existing);
            Assert.Equal(8.5, existing!.Rating);

            // Update rating via bridge and verify reviewText is preserved
            await bridge.SetUserRatingAsync(userId, match, 10.0, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

            var updated = bridge.GetUserRating(userId, match);
            Assert.Equal(10.0, updated!.Rating);

            var savedJson = await File.ReadAllTextAsync(ratingsFile);
            Assert.Contains("Amazing fantasy anime!", savedJson);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ScoreSyncService_SyncsBothDirectionsAndSupportsDryRun()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"jf-sync-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var accountsFile = Path.Combine(tempDir, "accounts.json");
        var ratingsFile = Path.Combine(tempDir, "ratings.json");

        try
        {
            var userId = Guid.NewGuid();
            var itemFmaId = Guid.NewGuid();
            var itemBebopId = Guid.NewGuid();

            // Seed ratings.json with Bebop rated 10 in Jellyfin (newer than MAL's 0)
            await File.WriteAllTextAsync(ratingsFile, $$"""
            [
              {
                "id": "{{Guid.NewGuid()}}",
                "userId": "{{userId}}",
                "itemId": "{{itemBebopId}}",
                "rating": 9.6,
                "title": "Cowboy Bebop",
                "mediaType": "Series",
                "createdAt": "2026-05-01T00:00:00Z",
                "updatedAt": "2026-05-01T00:00:00Z"
              }
            ]
            """);

            var config = new PluginConfiguration
            {
                MalClientId = "cid",
                EnableScoreSync = true,
                ScoreSyncDirection = ScoreSyncDirection.Bidirectional,
                ScoreConflictStrategy = ScoreConflictStrategy.PreferNewest,
                SyncWithRatingsPlugin = true,
                MirrorToNativeJellyfinRating = false,
            };

            var accountRepo = new UserAccountRepository(accountsFile, NullLogger<UserAccountRepository>.Instance);
            accountRepo.SaveAccount(new UserMalAccount
            {
                JellyfinUserId = userId,
                MalUsername = "toma",
                AccessToken = "valid-oauth-token",
                TokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            });

            var fakeMal = new FakeScoreSyncMalClient();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var listService = new MalListService(fakeMal, accountRepo, new MalPkceHelper(), cache, () => config, NullLogger<MalListService>.Instance);
            var matcher = new LibraryMatcherService(null!, null!, () => config);
            var bridge = new RatingsPluginBridge(null, ratingsFile, null, null, null, () => config, NullLogger<RatingsPluginBridge>.Instance);
            var syncService = new ScoreSyncService(listService, matcher, bridge, accountRepo, () => config, NullLogger<ScoreSyncService>.Instance);

            var candidates = new List<LibraryItemCandidate>
            {
                new() { ItemId = itemFmaId, Name = "Fullmetal Alchemist: Brotherhood", MediaType = "Series" },
                new() { ItemId = itemBebopId, Name = "Cowboy Bebop", MediaType = "Series" },
            };

            // Dry run first -> reports changes without mutating MAL or ratings.json
            var preview = await syncService.SyncUserAsync(userId, dryRun: true, libraryCandidatesOverride: candidates);
            Assert.Equal(2, preview.MatchedItemsCount);
            Assert.Equal(1, preview.PushedToJellyfinCount);
            Assert.Equal(1, preview.PushedToMalCount);
            Assert.Empty(fakeMal.ScoreUpdates);

            // Live run -> pushes FMA (9) to ratings.json and Bebop (9.6 -> 10) to MAL
            var live = await syncService.SyncUserAsync(userId, dryRun: false, libraryCandidatesOverride: candidates);
            Assert.Equal(1, live.PushedToJellyfinCount);
            Assert.Equal(1, live.PushedToMalCount);
            Assert.Equal(10, fakeMal.ScoreUpdates[1]);

            var fmaRating = bridge.GetUserRating(userId, new LibraryMatchResult { IsInLibrary = true, JellyfinItemId = itemFmaId });
            Assert.NotNull(fmaRating);
            Assert.Equal(9.0, fmaRating!.Rating);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class FakeScoreSyncMalClient : IMalApiClient
    {
        public Dictionary<int, int> ScoreUpdates { get; } = new();

        public Task<List<MalAnimeListEntry>> GetUserAnimeListAsync(
            string username,
            string? accessToken = null,
            string? statusFilter = null,
            bool includeNsfw = false,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new List<MalAnimeListEntry>
            {
                new()
                {
                    Node = new MalAnimeNode { Id = 5114, Title = "Fullmetal Alchemist: Brotherhood", MediaType = "tv" },
                    ListStatus = new MalListStatus { Status = "completed", Score = 9, UpdatedAt = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc) },
                },
                new()
                {
                    Node = new MalAnimeNode { Id = 1, Title = "Cowboy Bebop", MediaType = "tv" },
                    ListStatus = new MalListStatus { Status = "completed", Score = 0, UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
                },
            });
        }

        public Task<MalOAuthTokenResponse> ExchangeCodeForTokenAsync(string authorizationCode, string codeVerifier, string? redirectUri = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<MalOAuthTokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<MalUserProfile> GetAuthenticatedUserAsync(string accessToken, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<MalListStatus> UpdateAnimeListStatusAsync(
            int animeId,
            string accessToken,
            int? score = null,
            string? status = null,
            int? numWatchedEpisodes = null,
            CancellationToken cancellationToken = default)
        {
            if (score.HasValue)
            {
                ScoreUpdates[animeId] = score.Value;
            }

            return Task.FromResult(new MalListStatus { Score = score ?? 0 });
        }

        public Task<List<MalAnimeNode>> SearchAnimeAsync(string query, int limit = 6, bool includeNsfw = true, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<MalAnimeNode>());

        public Task<(bool Success, int StatusCode, string Message)> TestClientIdAsync(string? clientIdOverride = null, CancellationToken cancellationToken = default)
            => Task.FromResult((true, 200, "OK"));
    }
}
