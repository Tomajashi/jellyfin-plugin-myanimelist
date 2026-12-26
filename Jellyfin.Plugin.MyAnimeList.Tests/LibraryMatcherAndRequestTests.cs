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
        Assert.Equal("SeasonMatch", matches[25777].MatchMethod);
        Assert.Equal(2, matches[25777].MatchedSeasonNumber);

        Assert.True(matches[32281].IsInLibrary);
        Assert.Equal("Movie", matches[32281].JellyfinMediaType);

        Assert.False(matches[99999].IsInLibrary);
    }

    [Fact]
    public void LibraryMatcher_HandlesMultiSeasonSequelsPartsRomanNumeralsAndArcSubtitlesGracefully()
    {
        var matcher = new LibraryMatcherService(
            libraryManager: null!,
            userManager: null!,
            () => new PluginConfiguration { LibraryMatchConfidenceThreshold = 0.85 });

        var library = new List<LibraryItemCandidate>
        {
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Attack on Titan",
                MediaType = "Series",
                ProductionYear = 2013,
                SeasonNumbers = [1, 2, 3, 4],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Mushoku Tensei: Jobless Reincarnation",
                MediaType = "Series",
                ProductionYear = 2021,
                SeasonNumbers = [1, 2],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Overlord",
                MediaType = "Series",
                ProductionYear = 2015,
                SeasonNumbers = [1, 2, 3, 4],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Mob Psycho 100",
                MediaType = "Series",
                ProductionYear = 2016,
                SeasonNumbers = [1, 2, 3],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Demon Slayer: Kimetsu no Yaiba",
                MediaType = "Series",
                ProductionYear = 2019,
                SeasonNumbers = [1, 2, 3, 4],
                SeasonNames = ["Entertainment District Arc", "Swordsmith Village Arc", "Hashira Training Arc"],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "My Hero Academia",
                MediaType = "Series",
                ProductionYear = 2016,
                SeasonNumbers = [1, 2, 3, 4, 5, 6, 7],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Kaguya-sama: Love is War",
                MediaType = "Series",
                ProductionYear = 2019,
                SeasonNumbers = [1, 2, 3],
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Steins;Gate",
                MediaType = "Series",
                ProductionYear = 2011,
            },
            new()
            {
                ItemId = Guid.NewGuid(),
                Name = "Fate/stay night",
                MediaType = "Series",
                ProductionYear = 2006,
            },
        };

        var entries = new List<MalAnimeListEntry>
        {
            // Stacked suffixes + huge year gap (2022 vs 2013)
            new() { Node = new MalAnimeNode { Id = 101, Title = "Shingeki no Kyojin Season 3 Part 2", AlternativeTitles = new MalAlternativeTitles { En = "Attack on Titan Season 3 Part 2" }, MediaType = "tv", StartSeason = new MalStartSeason { Year = 2019 } } },
            new() { Node = new MalAnimeNode { Id = 102, Title = "Shingeki no Kyojin: The Final Season Part 2", AlternativeTitles = new MalAlternativeTitles { En = "Attack on Titan: The Final Season Part 2" }, MediaType = "tv", StartSeason = new MalStartSeason { Year = 2022 } } },
            new() { Node = new MalAnimeNode { Id = 103, Title = "Shingeki no Kyojin: The Final Season - Kanketsu-hen", AlternativeTitles = new MalAlternativeTitles { En = "Attack on Titan: Final Season - The Final Chapters" }, MediaType = "special", StartSeason = new MalStartSeason { Year = 2023 } } },

            // Roman numeral before colon + Part 2
            new() { Node = new MalAnimeNode { Id = 201, Title = "Mushoku Tensei II: Isekai Ittara Honki Dasu Part 2", AlternativeTitles = new MalAlternativeTitles { En = "Mushoku Tensei: Jobless Reincarnation Season 2 Part 2" }, MediaType = "tv", StartSeason = new MalStartSeason { Year = 2024 } } },

            // Trailing Roman numerals
            new() { Node = new MalAnimeNode { Id = 301, Title = "Overlord II", MediaType = "tv", StartSeason = new MalStartSeason { Year = 2018 } } },
            new() { Node = new MalAnimeNode { Id = 302, Title = "Overlord IV", MediaType = "tv", StartSeason = new MalStartSeason { Year = 2022 } } },

            // Preserving "100" while stripping "III"
            new() { Node = new MalAnimeNode { Id = 401, Title = "Mob Psycho 100 III", MediaType = "tv", StartSeason = new MalStartSeason { Year = 2022 } } },

            // Arc subtitles matching right-hand colon segment & Jellyfin SeasonName
            new() { Node = new MalAnimeNode { Id = 501, Title = "Kimetsu no Yaiba: Yuukaku-hen", AlternativeTitles = new MalAlternativeTitles { En = "Demon Slayer: Kimetsu no Yaiba Entertainment District Arc" }, MediaType = "tv", StartSeason = new MalStartSeason { Year = 2021 } } },
            new() { Node = new MalAnimeNode { Id = 502, Title = "Kimetsu no Yaiba: Hashira Geiko-hen", MediaType = "tv", StartSeason = new MalStartSeason { Year = 2024 } } },

            // Trailing digit season marker
            new() { Node = new MalAnimeNode { Id = 601, Title = "Boku no Hero Academia 6th Season", AlternativeTitles = new MalAlternativeTitles { En = "My Hero Academia 6" }, MediaType = "tv", StartSeason = new MalStartSeason { Year = 2022 } } },

            // Punctuation + dash subtitle
            new() { Node = new MalAnimeNode { Id = 701, Title = "Kaguya-sama wa Kokurasetai: Ultra Romantic", AlternativeTitles = new MalAlternativeTitles { En = "Kaguya-sama: Love is War -Ultra Romantic-" }, MediaType = "tv", StartSeason = new MalStartSeason { Year = 2022 } } },

            // Negative tests: must NOT false-match!
            new() { Node = new MalAnimeNode { Id = 801, Title = "Steins;Gate 0", MediaType = "tv", StartSeason = new MalStartSeason { Year = 2018 } } },
            new() { Node = new MalAnimeNode { Id = 802, Title = "Fate/Zero", MediaType = "tv", StartSeason = new MalStartSeason { Year = 2011 } } },
            new() { Node = new MalAnimeNode { Id = 803, Title = "Kimetsu no Yaiba Movie: Mugen Ressha-hen", AlternativeTitles = new MalAlternativeTitles { En = "Demon Slayer: Kimetsu no Yaiba - The Movie: Mugen Train" }, MediaType = "movie", StartSeason = new MalStartSeason { Year = 2020 } } },
        };

        var matches = matcher.MatchEntries(entries, library);

        Assert.True(matches[101].IsInLibrary);
        Assert.Equal(3, matches[101].MatchedSeasonNumber);
        Assert.Equal(4, matches[101].LibrarySeasonCount);

        Assert.True(matches[102].IsInLibrary);
        Assert.True(matches[103].IsInLibrary);

        Assert.True(matches[201].IsInLibrary);
        Assert.Equal(2, matches[201].MatchedSeasonNumber);

        Assert.True(matches[301].IsInLibrary);
        Assert.Equal(2, matches[301].MatchedSeasonNumber);
        Assert.True(matches[302].IsInLibrary);
        Assert.Equal(4, matches[302].MatchedSeasonNumber);

        Assert.True(matches[401].IsInLibrary);
        Assert.Equal(3, matches[401].MatchedSeasonNumber);

        Assert.True(matches[501].IsInLibrary);
        Assert.True(matches[502].IsInLibrary);

        Assert.True(matches[601].IsInLibrary);
        Assert.Equal(6, matches[601].MatchedSeasonNumber);

        Assert.True(matches[701].IsInLibrary);

        // False-positive guards
        Assert.False(matches[801].IsInLibrary);
        Assert.False(matches[802].IsInLibrary);
        Assert.False(matches[803].IsInLibrary);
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
