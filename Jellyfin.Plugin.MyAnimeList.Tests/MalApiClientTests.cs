using System.Net;
using System.Text;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class MalApiClientTests
{
    [Fact]
    public void PkceHelper_GeneratesValidPlainChallengeAndConsumesOnce()
    {
        var helper = new MalPkceHelper();
        var userId = Guid.NewGuid();

        var (url, state) = helper.CreateAuthorizationSession(userId, "test-client-id", "https://jf.example/MyAnimeList/Auth/Callback");

        Assert.StartsWith("https://myanimelist.net/v1/oauth2/authorize?", url);
        Assert.Contains("response_type=code", url);
        Assert.Contains("client_id=test-client-id", url);
        Assert.Contains("code_challenge_method=plain", url);
        Assert.Contains($"state={Uri.EscapeDataString(state)}", url);
        Assert.Contains("redirect_uri=https%3A%2F%2Fjf.example%2FMyAnimeList%2FAuth%2FCallback", url);

        Assert.True(helper.TryConsumeSession(state, out var session));
        Assert.NotNull(session);
        Assert.Equal(userId, session!.JellyfinUserId);
        Assert.InRange(session.CodeVerifier.Length, 43, 128);

        // Second consume must fail to prevent replay.
        Assert.False(helper.TryConsumeSession(state, out _));
    }

    [Fact]
    public async Task GetUserAnimeListAsync_FollowsPaginationAndSendsClientIdHeader()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requests.Add(req);
            var json = req.RequestUri!.ToString().Contains("offset=2")
                ? """
                  {
                    "data": [
                      {
                        "node": { "id": 5114, "title": "Fullmetal Alchemist: Brotherhood", "media_type": "tv" },
                        "list_status": { "status": "completed", "score": 10, "num_episodes_watched": 64 }
                      }
                    ],
                    "paging": {}
                  }
                  """
                : """
                  {
                    "data": [
                      {
                        "node": {
                          "id": 1,
                          "title": "Cowboy Bebop",
                          "alternative_titles": { "en": "Cowboy Bebop", "ja": "カウボーイビバップ", "synonyms": [] },
                          "media_type": "tv",
                          "start_season": { "year": 1998, "season": "spring" }
                        },
                        "list_status": { "status": "watching", "score": 9, "num_episodes_watched": 12 }
                      }
                    ],
                    "paging": { "next": "https://api.myanimelist.net/v2/users/toma/animelist?offset=2" }
                  }
                  """;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        });

        var client = new MalApiClient(
            new SingleHandlerHttpClientFactory(handler),
            () => new PluginConfiguration { MalClientId = "my-client-id" },
            NullLogger<MalApiClient>.Instance);

        var list = await client.GetUserAnimeListAsync("toma");

        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal("my-client-id", r.Headers.GetValues("X-MAL-CLIENT-ID").Single()));
        Assert.Equal(2, list.Count);
        Assert.Equal(1, list[0].Node.Id);
        Assert.Equal(5114, list[1].Node.Id);
        Assert.Equal(10, list[1].ListStatus!.Score);
    }

    [Fact]
    public async Task UpdateAnimeListStatusAsync_SendsPutFormEncodedWithBearerToken()
    {
        HttpMethod? capturedMethod = null;
        string? capturedAuth = null;
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedMethod = req.Method;
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"completed","score":8,"num_episodes_watched":12}""", Encoding.UTF8, "application/json"),
            };
        });

        var client = new MalApiClient(
            new SingleHandlerHttpClientFactory(handler),
            () => new PluginConfiguration { MalClientId = "my-client-id" },
            NullLogger<MalApiClient>.Instance);

        var updated = await client.UpdateAnimeListStatusAsync(5114, "oauth-token-123", score: 8, status: "completed");

        Assert.Equal(HttpMethod.Put, capturedMethod);
        Assert.Equal("Bearer oauth-token-123", capturedAuth);
        Assert.Contains("score=8", capturedBody);
        Assert.Contains("status=completed", capturedBody);
        Assert.Equal(8, updated.Score);
    }

    [Fact]
    public async Task MalListService_RefreshesExpiredTokenBeforeFetchingList()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mal-accounts-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new UserAccountRepository(tempFile, NullLogger<UserAccountRepository>.Instance);
            var userId = Guid.NewGuid();
            repo.SaveAccount(new UserMalAccount
            {
                JellyfinUserId = userId,
                MalUsername = "toma",
                AccessToken = "old-token",
                RefreshToken = "refresh-1",
                TokenExpiresAtUtc = DateTime.UtcNow.AddMinutes(-10),
            });

            var fakeClient = new FakeMalApiClient();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var service = new MalListService(
                fakeClient,
                repo,
                new MalPkceHelper(),
                cache,
                () => new PluginConfiguration { MalClientId = "cid", ListCacheMinutes = 15 },
                NullLogger<MalListService>.Instance);

            var list = await service.GetAnimeListForUserAsync(userId);

            Assert.Single(list);
            Assert.Equal("new-token", fakeClient.LastAccessTokenUsed);
            var persisted = repo.GetAccount(userId);
            Assert.Equal("new-token", persisted!.AccessToken);
            Assert.Equal("refresh-2", persisted.RefreshToken);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeMalApiClient : IMalApiClient
    {
        public string? LastAccessTokenUsed { get; private set; }

        public Task<List<MalAnimeListEntry>> GetUserAnimeListAsync(
            string username,
            string? accessToken = null,
            string? statusFilter = null,
            bool includeNsfw = false,
            CancellationToken cancellationToken = default)
        {
            LastAccessTokenUsed = accessToken;
            return Task.FromResult(new List<MalAnimeListEntry>
            {
                new()
                {
                    Node = new MalAnimeNode { Id = 1, Title = "Cowboy Bebop" },
                    ListStatus = new MalListStatus { Status = "completed", Score = 9 },
                }
            });
        }

        public Task<MalOAuthTokenResponse> ExchangeCodeForTokenAsync(string authorizationCode, string codeVerifier, string? redirectUri = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<MalOAuthTokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
            => Task.FromResult(new MalOAuthTokenResponse
            {
                AccessToken = "new-token",
                RefreshToken = "refresh-2",
                ExpiresIn = 3600,
                TokenType = "Bearer",
            });

        public Task<MalUserProfile> GetAuthenticatedUserAsync(string accessToken, CancellationToken cancellationToken = default)
            => Task.FromResult(new MalUserProfile { Id = 42, Name = "toma" });

        public Task<MalListStatus> UpdateAnimeListStatusAsync(int animeId, string accessToken, int? score = null, string? status = null, int? numWatchedEpisodes = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new MalListStatus { Score = score ?? 0, Status = status ?? string.Empty });

        public Task<List<MalAnimeNode>> SearchAnimeAsync(string query, int limit = 6, bool includeNsfw = true, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<MalAnimeNode>());

        public Task<(bool Success, int StatusCode, string Message)> TestClientIdAsync(string? clientIdOverride = null, CancellationToken cancellationToken = default)
            => Task.FromResult((true, 200, "OK"));
    }
}
