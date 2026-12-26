using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// HTTP client for the official MyAnimeList API v2 (https://api.myanimelist.net/v2).
/// </summary>
public class MalApiClient : IMalApiClient
{
    public const string HttpClientName = "MyAnimeList";
    public const string ApiBaseUrl = "https://api.myanimelist.net/v2";
    public const string OAuthTokenUrl = "https://myanimelist.net/v1/oauth2/token";

    private const string DefaultFields =
        "list_status,alternative_titles,start_date,end_date,synopsis,mean,media_type,status,num_episodes,start_season,genres,nsfw,rating";

    private const int MaxPages = 50;
    private const int MaxRateLimitRetries = 3;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly ILogger<MalApiClient> _logger;

    public MalApiClient(
        IHttpClientFactory httpClientFactory,
        ILogger<MalApiClient> logger)
        : this(httpClientFactory, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), logger)
    {
    }

    public MalApiClient(
        IHttpClientFactory httpClientFactory,
        Func<PluginConfiguration> configProvider,
        ILogger<MalApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configProvider = configProvider;
        _logger = logger;
    }

    public async Task<List<MalAnimeListEntry>> GetUserAnimeListAsync(
        string username,
        string? accessToken = null,
        string? statusFilter = null,
        bool includeNsfw = false,
        CancellationToken cancellationToken = default)
    {
        var effectiveUser = string.IsNullOrWhiteSpace(username) ? "@me" : username.Trim();
        if (effectiveUser == "@me" && string.IsNullOrWhiteSpace(accessToken))
        {
            throw new InvalidOperationException("OAuth access token is required when fetching @me.");
        }

        var queryParts = new List<string>
        {
            $"fields={Uri.EscapeDataString(DefaultFields)}",
            "limit=1000",
            "sort=list_updated_at",
        };

        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            queryParts.Add($"status={Uri.EscapeDataString(statusFilter.Trim())}");
        }

        if (includeNsfw)
        {
            queryParts.Add("nsfw=true");
        }

        var userSegment = effectiveUser == "@me" ? "@me" : Uri.EscapeDataString(effectiveUser);
        var nextUrl = $"{ApiBaseUrl}/users/{userSegment}/animelist?{string.Join("&", queryParts)}";

        var results = new List<MalAnimeListEntry>();
        var pageCount = 0;

        while (!string.IsNullOrWhiteSpace(nextUrl) && pageCount < MaxPages)
        {
            pageCount++;
            using var response = await SendApiRequestAsync(
                HttpMethod.Get,
                nextUrl,
                accessToken,
                content: null,
                cancellationToken).ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw BuildApiException("fetch MyAnimeList anime list", response.StatusCode, body);
            }

            var page = JsonSerializer.Deserialize<MalAnimeListResponse>(body, JsonOptions);
            if (page?.Data is { Count: > 0 })
            {
                results.AddRange(page.Data);
            }

            nextUrl = page?.Paging?.Next;
        }

        return results;
    }

    public async Task<MalOAuthTokenResponse> ExchangeCodeForTokenAsync(
        string authorizationCode,
        string codeVerifier,
        string? redirectUri = null,
        CancellationToken cancellationToken = default)
    {
        var config = _configProvider();
        EnsureClientIdConfigured(config);

        var form = new Dictionary<string, string>
        {
            ["client_id"] = config.MalClientId.Trim(),
            ["grant_type"] = "authorization_code",
            ["code"] = authorizationCode,
            ["code_verifier"] = codeVerifier,
        };

        if (!string.IsNullOrWhiteSpace(config.MalClientSecret))
        {
            form["client_secret"] = config.MalClientSecret.Trim();
        }

        if (!string.IsNullOrWhiteSpace(redirectUri))
        {
            form["redirect_uri"] = redirectUri.Trim();
        }

        return await PostOAuthTokenAsync(form, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MalOAuthTokenResponse> RefreshTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        var config = _configProvider();
        EnsureClientIdConfigured(config);

        var form = new Dictionary<string, string>
        {
            ["client_id"] = config.MalClientId.Trim(),
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        };

        if (!string.IsNullOrWhiteSpace(config.MalClientSecret))
        {
            form["client_secret"] = config.MalClientSecret.Trim();
        }

        return await PostOAuthTokenAsync(form, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MalUserProfile> GetAuthenticatedUserAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new ArgumentException("Access token is required.", nameof(accessToken));
        }

        using var response = await SendApiRequestAsync(
            HttpMethod.Get,
            $"{ApiBaseUrl}/users/@me",
            accessToken,
            content: null,
            cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw BuildApiException("fetch authenticated MAL profile", response.StatusCode, body);
        }

        return JsonSerializer.Deserialize<MalUserProfile>(body, JsonOptions)
            ?? throw new InvalidOperationException("MyAnimeList returned an empty user profile response.");
    }

    public async Task<MalListStatus> UpdateAnimeListStatusAsync(
        int animeId,
        string accessToken,
        int? score = null,
        string? status = null,
        int? numWatchedEpisodes = null,
        CancellationToken cancellationToken = default)
    {
        if (animeId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(animeId), "MAL anime ID must be positive.");
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new InvalidOperationException("OAuth access token is required to update a MyAnimeList entry.");
        }

        var fields = new List<KeyValuePair<string, string>>();
        if (score.HasValue)
        {
            if (score.Value is < 0 or > 10)
            {
                throw new ArgumentOutOfRangeException(nameof(score), "MAL score must be between 0 and 10.");
            }

            fields.Add(new KeyValuePair<string, string>("score", score.Value.ToString()));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            fields.Add(new KeyValuePair<string, string>("status", status.Trim()));
        }

        if (numWatchedEpisodes.HasValue)
        {
            fields.Add(new KeyValuePair<string, string>("num_watched_episodes", Math.Max(0, numWatchedEpisodes.Value).ToString()));
        }

        if (fields.Count == 0)
        {
            throw new ArgumentException("At least one list status field must be provided.");
        }

        var url = $"{ApiBaseUrl}/anime/{animeId}/my_list_status";
        using var response = await SendApiRequestAsync(
            HttpMethod.Put,
            url,
            accessToken,
            () => new FormUrlEncodedContent(fields),
            cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw BuildApiException($"update MAL anime {animeId}", response.StatusCode, body);
        }

        return JsonSerializer.Deserialize<MalListStatus>(body, JsonOptions)
            ?? new MalListStatus { Score = score ?? 0, Status = status ?? string.Empty };
    }

    public async Task<List<MalAnimeNode>> SearchAnimeAsync(
        string query,
        int limit = 6,
        bool includeNsfw = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        // MAL API v2 limits search query length to 64 characters.
        var trimmed = query.Trim();
        if (trimmed.Length > 64)
        {
            trimmed = trimmed[..64].Trim();
        }

        var clampedLimit = Math.Clamp(limit, 1, 20);
        var fields = "id,title,main_picture,alternative_titles,start_date,start_season,media_type,num_episodes,mean,genres,nsfw,rating";
        var url = $"{ApiBaseUrl}/anime?q={Uri.EscapeDataString(trimmed)}&limit={clampedLimit}&fields={Uri.EscapeDataString(fields)}";
        if (includeNsfw)
        {
            url += "&nsfw=true";
        }

        using var response = await SendApiRequestAsync(
            HttpMethod.Get,
            url,
            accessToken: null,
            content: null,
            cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw BuildApiException($"search MyAnimeList for \"{trimmed}\"", response.StatusCode, body);
        }

        var parsed = JsonSerializer.Deserialize<MalAnimeListResponse>(body, JsonOptions);
        return parsed?.Data
            .Where(d => d.Node != null && d.Node.Id > 0)
            .Select(d => d.Node)
            .ToList() ?? [];
    }

    public async Task<(bool Success, int StatusCode, string Message)> TestClientIdAsync(
        string? clientIdOverride = null,
        CancellationToken cancellationToken = default)
    {
        var clientId = string.IsNullOrWhiteSpace(clientIdOverride)
            ? _configProvider().MalClientId
            : clientIdOverride;

        if (string.IsNullOrWhiteSpace(clientId))
        {
            return (false, 400, "MyAnimeList Client ID is empty. Paste your Client ID from https://myanimelist.net/apiconfig and save settings.");
        }

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/anime/1?fields=id,title");
            request.Headers.Add("X-MAL-CLIENT-ID", clientId.Trim());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return (true, (int)response.StatusCode, "MyAnimeList Client ID is valid! Successfully queried MAL API v2.");
            }

            var snippet = body.Length > 250 ? body[..250] : body;
            return (false, (int)response.StatusCode, $"MAL API returned HTTP {(int)response.StatusCode} ({response.StatusCode}). {snippet}".Trim());
        }
        catch (Exception ex)
        {
            return (false, 0, $"Could not reach api.myanimelist.net: {ex.Message}");
        }
    }

    private async Task<MalOAuthTokenResponse> PostOAuthTokenAsync(
        Dictionary<string, string> form,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, OAuthTokenUrl)
        {
            Content = new FormUrlEncodedContent(form),
        };

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw BuildApiException("exchange MyAnimeList OAuth token", response.StatusCode, body);
        }

        return JsonSerializer.Deserialize<MalOAuthTokenResponse>(body, JsonOptions)
            ?? throw new InvalidOperationException("MyAnimeList returned an empty OAuth token response.");
    }

    private async Task<HttpResponseMessage> SendApiRequestAsync(
        HttpMethod method,
        string url,
        string? accessToken,
        Func<HttpContent>? content,
        CancellationToken cancellationToken)
    {
        var config = _configProvider();
        EnsureClientIdConfigured(config);

        var client = _httpClientFactory.CreateClient(HttpClientName);

        for (var attempt = 0; attempt <= MaxRateLimitRetries; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Add("X-MAL-CLIENT-ID", config.MalClientId.Trim());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            if (!string.IsNullOrWhiteSpace(accessToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());
            }

            if (content != null)
            {
                request.Content = content();
            }

            var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == MaxRateLimitRetries)
            {
                return response;
            }

            var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
            var clampedDelay = retryAfter > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : retryAfter;
            _logger.LogWarning("MyAnimeList rate limited request to {Url}; retrying in {DelayMs} ms", url, clampedDelay.TotalMilliseconds);
            response.Dispose();
            await Task.Delay(clampedDelay, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Unreachable rate-limit retry loop exit.");
    }

    private static void EnsureClientIdConfigured(PluginConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(config.MalClientId))
        {
            throw new InvalidOperationException(
                "MyAnimeList Client ID is not configured. Add your MAL API v2 Client ID in Dashboard -> Plugins -> MyAnimeList.");
        }
    }

    private static HttpRequestException BuildApiException(string action, HttpStatusCode statusCode, string responseBody)
    {
        var snippet = string.IsNullOrWhiteSpace(responseBody)
            ? string.Empty
            : responseBody.Length > 300 ? responseBody[..300] : responseBody;

        var hint = statusCode switch
        {
            HttpStatusCode.Unauthorized => " Check your MAL Client ID or reconnect your MAL OAuth account.",
            HttpStatusCode.Forbidden => " The MAL list may be private; connect via OAuth 2.0 to access private lists.",
            HttpStatusCode.NotFound => " Verify that the MyAnimeList username or anime ID exists.",
            _ => string.Empty,
        };

        return new HttpRequestException(
            $"Failed to {action} (HTTP {(int)statusCode} {statusCode}).{hint} {snippet}".Trim(),
            inner: null,
            statusCode: statusCode);
    }
}
