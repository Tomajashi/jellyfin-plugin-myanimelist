using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// HTTP client for Jellyseerr / Overseerr / Seerr v1 API.
/// </summary>
public class JellyseerrClient : IJellyseerrClient
{
    public const string HttpClientName = "Jellyseerr";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly ILogger<JellyseerrClient> _logger;

    public JellyseerrClient(IHttpClientFactory httpClientFactory, ILogger<JellyseerrClient> logger)
        : this(httpClientFactory, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), logger)
    {
    }

    public JellyseerrClient(
        IHttpClientFactory httpClientFactory,
        Func<PluginConfiguration> configProvider,
        ILogger<JellyseerrClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configProvider = configProvider;
        _logger = logger;
    }

    public bool IsConfigured
    {
        get
        {
            var cfg = _configProvider();
            return cfg.EnableJellyseerr
                && !string.IsNullOrWhiteSpace(cfg.JellyseerrUrl)
                && !string.IsNullOrWhiteSpace(cfg.JellyseerrApiKey);
        }
    }

    public async Task<JellyseerrTestResultDto> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var cfg = _configProvider();
        if (string.IsNullOrWhiteSpace(cfg.JellyseerrUrl) || string.IsNullOrWhiteSpace(cfg.JellyseerrApiKey))
        {
            return new JellyseerrTestResultDto
            {
                Connected = false,
                Message = "Jellyseerr URL and API key must both be configured.",
            };
        }

        try
        {
            var baseUrl = NormalizeBaseUrl(cfg.JellyseerrUrl);
            using var response = await SendAsync(HttpMethod.Get, $"{baseUrl}/api/v1/status", cfg.JellyseerrApiKey, null, cancellationToken)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new JellyseerrTestResultDto
                {
                    Connected = false,
                    Message = $"Jellyseerr returned HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                };
            }

            var status = JsonSerializer.Deserialize<SeerrStatusResponse>(body, JsonOptions);
            return new JellyseerrTestResultDto
            {
                Connected = true,
                Version = status?.Version,
                Message = $"Connected to Jellyseerr/Overseerr {status?.Version ?? "unknown"}.",
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Jellyseerr connection test failed");
            return new JellyseerrTestResultDto
            {
                Connected = false,
                Message = $"Failed to reach Jellyseerr: {ex.Message}",
            };
        }
    }

    public async Task<JellyseerrRequestOutcome> SearchAndRequestAsync(
        string title,
        string? englishTitle,
        string? malMediaType,
        int? year,
        CancellationToken cancellationToken = default)
    {
        var cfg = _configProvider();
        if (!IsConfigured)
        {
            return new JellyseerrRequestOutcome
            {
                Success = false,
                Message = "Jellyseerr integration is not enabled.",
            };
        }

        var baseUrl = NormalizeBaseUrl(cfg.JellyseerrUrl);
        var targetMediaType = string.Equals(malMediaType, "movie", StringComparison.OrdinalIgnoreCase)
            ? "movie"
            : "tv";

        var searchQueries = new List<string>();
        if (!string.IsNullOrWhiteSpace(englishTitle))
        {
            searchQueries.Add(englishTitle.Trim());
        }

        if (!string.IsNullOrWhiteSpace(title) && !searchQueries.Contains(title.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            searchQueries.Add(title.Trim());
        }

        SeerrSearchResult? bestMatch = null;
        double bestScore = 0;

        foreach (var query in searchQueries)
        {
            var url = $"{baseUrl}/api/v1/search?query={Uri.EscapeDataString(query)}&page=1";
            using var searchResp = await SendAsync(HttpMethod.Get, url, cfg.JellyseerrApiKey, null, cancellationToken)
                .ConfigureAwait(false);
            if (!searchResp.IsSuccessStatusCode)
            {
                continue;
            }

            var body = await searchResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<SeerrSearchResponse>(body, JsonOptions);
            if (parsed?.Results == null)
            {
                continue;
            }

            foreach (var candidate in parsed.Results)
            {
                if (!string.Equals(candidate.MediaType, targetMediaType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var score = ScoreCandidate(candidate, title, englishTitle, year);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMatch = candidate;
                }
            }

            if (bestMatch != null && bestScore >= 0.90)
            {
                break;
            }
        }

        if (bestMatch == null || bestScore < 0.65)
        {
            return new JellyseerrRequestOutcome
            {
                Success = false,
                Message = $"Could not find a confident TMDB match in Jellyseerr for \"{englishTitle ?? title}\". Saved in Jellyfin built-in queue.",
            };
        }

        // MediaInfo status: 3 = Processing, 4 = Partially Available, 5 = Available
        if (bestMatch.MediaInfo?.Status is 5)
        {
            return new JellyseerrRequestOutcome
            {
                Success = true,
                AlreadyAvailable = true,
                TmdbId = bestMatch.Id,
                Message = "Jellyseerr reports this title is already available.",
            };
        }

        object payload = targetMediaType == "tv"
            ? new { mediaType = "tv", mediaId = bestMatch.Id, seasons = "all" }
            : new { mediaType = "movie", mediaId = bestMatch.Id };

        var jsonPayload = JsonSerializer.Serialize(payload);
        using var reqResp = await SendAsync(
            HttpMethod.Post,
            $"{baseUrl}/api/v1/request",
            cfg.JellyseerrApiKey,
            new StringContent(jsonPayload, Encoding.UTF8, "application/json"),
            cancellationToken).ConfigureAwait(false);

        var respBody = await reqResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (reqResp.StatusCode == HttpStatusCode.Conflict)
        {
            return new JellyseerrRequestOutcome
            {
                Success = true,
                AlreadyRequested = true,
                TmdbId = bestMatch.Id,
                Message = "Title was already requested in Jellyseerr.",
            };
        }

        if (!reqResp.IsSuccessStatusCode)
        {
            return new JellyseerrRequestOutcome
            {
                Success = false,
                TmdbId = bestMatch.Id,
                Message = $"Jellyseerr request failed (HTTP {(int)reqResp.StatusCode}): {Truncate(respBody, 200)}",
            };
        }

        var created = JsonSerializer.Deserialize<SeerrCreateRequestResponse>(respBody, JsonOptions);
        return new JellyseerrRequestOutcome
        {
            Success = true,
            TmdbId = bestMatch.Id,
            ExternalRequestId = created?.Id.ToString(CultureInfo.InvariantCulture),
            Message = "Submitted request to Jellyseerr.",
        };
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string url,
        string apiKey,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add("X-Api-Key", apiKey.Trim());
        return await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static double ScoreCandidate(SeerrSearchResult candidate, string title, string? englishTitle, int? year)
    {
        var candidateTitles = new[] { candidate.Name, candidate.OriginalName, candidate.Title, candidate.OriginalTitle }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => LibraryMatcherService.NormalizeTitle(t!))
            .Where(t => t.Length > 0)
            .ToList();

        var queryTitles = new[] { title, englishTitle }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => LibraryMatcherService.NormalizeTitle(t!))
            .Where(t => t.Length > 0)
            .ToList();

        double bestSim = 0;
        foreach (var qt in queryTitles)
        {
            foreach (var ct in candidateTitles)
            {
                var sim = LibraryMatcherService.ComputeSimilarity(qt, ct);
                if (sim > bestSim)
                {
                    bestSim = sim;
                }
            }
        }

        var candidateYear = ParseYear(candidate.FirstAirDate ?? candidate.ReleaseDate);
        if (year.HasValue && candidateYear.HasValue)
        {
            var diff = Math.Abs(year.Value - candidateYear.Value);
            if (diff == 0)
            {
                bestSim += 0.05;
            }
            else if (diff > 2)
            {
                bestSim -= 0.1;
            }
        }

        return Math.Min(1.0, bestSim);
    }

    private static int? ParseYear(string? date)
    {
        if (!string.IsNullOrWhiteSpace(date) && date.Length >= 4
            && int.TryParse(date[..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year))
        {
            return year;
        }

        return null;
    }

    private static string NormalizeBaseUrl(string url) => url.Trim().TrimEnd('/');

    private static string Truncate(string value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : (value.Length <= max ? value : value[..max]);

    private sealed class SeerrStatusResponse
    {
        [JsonPropertyName("version")]
        public string? Version { get; set; }
    }

    private sealed class SeerrSearchResponse
    {
        [JsonPropertyName("results")]
        public List<SeerrSearchResult> Results { get; set; } = [];
    }

    private sealed class SeerrSearchResult
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("mediaType")]
        public string? MediaType { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("originalName")]
        public string? OriginalName { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("originalTitle")]
        public string? OriginalTitle { get; set; }

        [JsonPropertyName("firstAirDate")]
        public string? FirstAirDate { get; set; }

        [JsonPropertyName("releaseDate")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("mediaInfo")]
        public SeerrMediaInfo? MediaInfo { get; set; }
    }

    private sealed class SeerrMediaInfo
    {
        [JsonPropertyName("status")]
        public int Status { get; set; }
    }

    private sealed class SeerrCreateRequestResponse
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
    }
}
