using System.Net;
using System.Text;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MyAnimeList.Tests;

public class LibraryMatcherAndRequestTests
{
    [Fact]
    public void LibraryMatcher_MatchesByProviderId_ExactEnglishTitle_SeasonStripped_AndFuzzy()
    {
        var matcher = new LibraryMatcherService(
            libraryManager: null!,
            userManager: null!,
            () => new PluginConfiguration { LibraryMatchConfidenceThreshold = 0.85 });

        var entries = new List<MalAnimeListEntry>
        {
            new()
            {
                Node = new MalAnimeNode { Id = 5114, Title = "Fullmetal Alchemist: Brotherhood", MediaType = "tv" },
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
                    Id = 32281,
                    Title = "Kimi no Na wa.",
                    AlternativeTitles = new MalAlternativeTitles { En = "Your Name." },
                    MediaType = "movie",
                    StartSeason = new MalStartSeason { Year = 2016 },
                },
            },
            new()
            {
                Node = new MalAnimeNode
                {
                    Id = 99999,
                    Title = "Completely Missing Anime",
                    MediaType = "tv",
                    StartSeason = new MalStartSeason { Year = 2025 },
                },
            },
        };

        var library = new List<LibraryItemCandidate>
        {
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "FMA Brotherhood",
                MediaType = "Series",
                ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Mal"] = "5114" },
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Frieren: Beyond Journey's End",
                MediaType = "Series",
                ProductionYear = 2023,
                ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Tmdb"] = "209867" },
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Attack on Titan",
                MediaType = "Series",
                ProductionYear = 2013,
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Your Name",
                MediaType = "Movie",
                ProductionYear = 2016,
            },
        };

        var matches = matcher.MatchEntries(entries, library);

        Assert.True(matches[5114].IsInLibrary);
        Assert.Equal("ProviderId", matches[5114].MatchMethod);
        Assert.Equal(1.0, matches[5114].Confidence);

        Assert.True(matches[52991].IsInLibrary);
        Assert.Equal("ExactTitle", matches[52991].MatchMethod);
        Assert.Equal("209867", matches[52991].TmdbId);

        Assert.True(matches[25777].IsInLibrary);
        Assert.Equal("ExactTitle", matches[25777].MatchMethod);

        Assert.True(matches[32281].IsInLibrary);
        Assert.Equal("Movie", matches[32281].JellyfinMediaType);

        Assert.False(matches[99999].IsInLibrary);
    }

    [Fact]
    public async Task AnimeRequestService_ForwardsToJellyseerrAndPreventsDuplicates()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mal-requests-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new AnimeRequestRepository(tempFile, NullLogger<AnimeRequestRepository>.Instance);
            var handler = new StubHttpMessageHandler((req, _) =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("/api/v1/search"))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """{"results":[{"id":209867,"mediaType":"tv","name":"Frieren: Beyond Journey's End","firstAirDate":"2023-09-29"}]}""",
                            Encoding.UTF8,
                            "application/json"),
                    });
                }

                if (url.Contains("/api/v1/request"))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = new StringContent("""{"id":777}""", Encoding.UTF8, "application/json"),
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            var config = new PluginConfiguration
            {
                EnableJellyseerr = true,
                JellyseerrUrl = "http://jellyseerr.local:5055",
                JellyseerrApiKey = "secret-key",
            };

            var seerrClient = new JellyseerrClient(
                new SingleHandlerHttpClientFactory(handler),
                () => config,
                NullLogger<JellyseerrClient>.Instance);

            var service = new AnimeRequestService(repo, seerrClient, () => config, NullLogger<AnimeRequestService>.Instance);
            var userId = Guid.NewGuid();

            var created = await service.CreateRequestAsync(userId, "toma", new CreateAnimeRequestDto
            {
                MalId = 52991,
                Title = "Sousou no Frieren",
                EnglishTitle = "Frieren: Beyond Journey's End",
                MediaType = "tv",
                Year = 2023,
            });

            Assert.Equal(AnimeRequestStatus.SubmittedToSeerr, created.Status);
            Assert.Equal("Jellyseerr", created.ExternalProvider);
            Assert.Equal("777", created.ExternalRequestId);
            Assert.Equal(209867, created.ExternalTmdbId);

            // Second request for same MAL ID returns existing request without duplicating.
            var duplicate = await service.CreateRequestAsync(userId, "toma", new CreateAnimeRequestDto
            {
                MalId = 52991,
                Title = "Sousou no Frieren",
            });

            Assert.Equal(created.Id, duplicate.Id);
            Assert.Single(repo.GetAll());

            // Auto-marking available once it enters the library.
            var updatedCount = repo.MarkAvailableForMalIds([52991]);
            Assert.Equal(1, updatedCount);
            Assert.Equal(AnimeRequestStatus.Available, repo.GetById(created.Id)!.Status);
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
}
