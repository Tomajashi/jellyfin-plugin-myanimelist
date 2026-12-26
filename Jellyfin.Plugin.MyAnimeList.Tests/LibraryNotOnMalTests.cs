using System.Net;
using System.Text;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class LibraryNotOnMalTests
{
    [Fact]
    public void FindLibraryItemsNotInMal_ExcludesMatchedSeriesIncludingMultiSeasonAndReturnsUnmatched()
    {
        var matcher = new LibraryMatcherService(
            libraryManager: null!,
            userManager: null!,
            () => new PluginConfiguration { LibraryMatchConfidenceThreshold = 0.85 });

        var aotId = Guid.NewGuid();
        var frierenId = Guid.NewGuid();
        var vinlandId = Guid.NewGuid();
        var akiraId = Guid.NewGuid();

        var library = new List<LibraryItemCandidate>
        {
            new() { ItemId = aotId, Name = "Attack on Titan", MediaType = "Series", ProductionYear = 2013, SeasonNumbers = [1, 2, 3, 4] },
            new() { ItemId = frierenId, Name = "Frieren: Beyond Journey's End", MediaType = "Series", ProductionYear = 2023 },
            new() { ItemId = vinlandId, Name = "Vinland Saga", MediaType = "Series", ProductionYear = 2019, IsPlayed = true },
            new() { ItemId = akiraId, Name = "Akira", MediaType = "Movie", ProductionYear = 1988, ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Mal"] = "47" } },
        };

        var malEntries = new List<MalAnimeListEntry>
        {
            // Only Season 2 on MAL — should still mark Attack on Titan series as present on MAL
            new()
            {
                Node = new MalAnimeNode
                {
                    Id = 25777,
                    Title = "Shingeki no Kyojin Season 2",
                    AlternativeTitles = new MalAlternativeTitles { En = "Attack on Titan Season 2" },
                    MediaType = "tv",
                    StartSeason = new MalStartSeason { Year = 2017 },
                },
            },
            new()
            {
                Node = new MalAnimeNode
                {
                    Id = 52991,
                    Title = "Sousou no Frieren",
                    AlternativeTitles = new MalAlternativeTitles { En = "Frieren: Beyond Journey's End" },
                    MediaType = "tv",
                    StartSeason = new MalStartSeason { Year = 2023 },
                },
            },
        };

        var notOnMal = matcher.FindLibraryItemsNotInMal(malEntries, library);

        Assert.Equal(2, notOnMal.Count);
        Assert.Equal(["Akira", "Vinland Saga"], notOnMal.Select(i => i.Name).ToArray());
        Assert.Equal(47, LibraryMatcherService.ExtractProviderMalId(notOnMal[0]));
    }

    [Fact]
    public async Task SearchAnimeAsync_ParsesMalV2SearchResponse()
    {
        var handler = new StubHandler((req, _) =>
        {
            Assert.Contains("/v2/anime?q=Vinland%20Saga", req.RequestUri!.AbsoluteUri);
            Assert.Equal("my-cid", req.Headers.GetValues("X-MAL-CLIENT-ID").Single());

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "data": [
                        {
                          "node": {
                            "id": 37521,
                            "title": "Vinland Saga",
                            "alternative_titles": { "en": "Vinland Saga" },
                            "media_type": "tv",
                            "num_episodes": 24,
                            "mean": 8.75,
                            "start_season": { "year": 2019, "season": "summer" },
                            "nsfw": "white"
                          }
                        }
                      ]
                    }
                    """,
                    Encoding.UTF8,
                    "application/json"),
            });
        });

        var client = new MalApiClient(
            new SingleFactory(handler),
            () => new PluginConfiguration { MalClientId = "my-cid" },
            NullLogger<MalApiClient>.Instance);

        var results = await client.SearchAnimeAsync("Vinland Saga", limit: 5);

        Assert.Single(results);
        Assert.Equal(37521, results[0].Id);
        Assert.Equal("Vinland Saga", results[0].Title);
        Assert.Equal(2019, results[0].StartSeason!.Year);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => fn(request, cancellationToken);
    }

    private sealed class SingleFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
