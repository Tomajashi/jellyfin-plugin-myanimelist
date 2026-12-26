using System.Net;
using System.Net.Mime;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Jellyfin.Plugin.MyAnimeList.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Api;

/// <summary>
/// REST API controller for linking MAL accounts, browsing/filtering MAL lists against the Jellyfin library,
/// and requesting missing anime.
/// </summary>
[ApiController]
[Route("MyAnimeList")]
[Produces(MediaTypeNames.Application.Json)]
public partial class MyAnimeListController : ControllerBase
{
    private readonly MalListService _malListService;
    private readonly IMalApiClient _malApiClient;
    private readonly LibraryMatcherService _libraryMatcher;
    private readonly AnimeRequestService _requestService;
    private readonly AnimeRequestRepository _requestRepository;
    private readonly IJellyseerrClient _jellyseerrClient;
    private readonly ScoreSyncService _scoreSyncService;
    private readonly IUserManager _userManager;
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<MyAnimeListController> _logger;

    public MyAnimeListController(
        MalListService malListService,
        IMalApiClient malApiClient,
        LibraryMatcherService libraryMatcher,
        AnimeRequestService requestService,
        AnimeRequestRepository requestRepository,
        IJellyseerrClient jellyseerrClient,
        ScoreSyncService scoreSyncService,
        IUserManager userManager,
        ISessionManager sessionManager,
        ILogger<MyAnimeListController> logger)
    {
        _malListService = malListService;
        _malApiClient = malApiClient;
        _libraryMatcher = libraryMatcher;
        _requestService = requestService;
        _requestRepository = requestRepository;
        _jellyseerrClient = jellyseerrClient;
        _scoreSyncService = scoreSyncService;
        _userManager = userManager;
        _sessionManager = sessionManager;
        _logger = logger;
    }

    [HttpGet("Account")]
    [Authorize]
    public async Task<ActionResult<UserMalAccountStatusDto>> GetAccountStatus([FromQuery] Guid? userId = null)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        return Ok(_malListService.GetAccountStatus(targetUserId));
    }

    [HttpPost("Account/Link")]
    [Authorize]
    public async Task<ActionResult<UserMalAccountStatusDto>> LinkPublicUsername(
        [FromBody] LinkAccountRequestDto request,
        [FromQuery] Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        try
        {
            var status = await _malListService.LinkPublicUsernameAsync(
                targetUserId,
                request.MalUsername,
                request.AutoSyncScores,
                cancellationToken).ConfigureAwait(false);
            return Ok(status);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to link MAL username for user {UserId}", targetUserId);
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("Auth/Start")]
    [Authorize]
    public async Task<ActionResult<OAuthStartResult>> StartOAuth([FromQuery] Guid? userId = null)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        try
        {
            var fallbackRedirect = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/MyAnimeList/Auth/Callback";
            var configuredRedirect = Plugin.Instance?.Configuration.MalRedirectUri;
            var redirectUri = string.IsNullOrWhiteSpace(configuredRedirect) ? fallbackRedirect : configuredRedirect;

            var result = _malListService.StartOAuthFlow(targetUserId, redirectUri);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("Auth/Callback")]
    [AllowAnonymous]
    [Produces("text/html")]
    public async Task<IActionResult> CompleteOAuth(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery] string? error_description,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            return Content(
                BuildOAuthHtml(false, $"MyAnimeList denied authorization: {WebUtility.HtmlEncode(error_description ?? error)}"),
                "text/html");
        }

        try
        {
            var status = await _malListService.CompleteOAuthFlowAsync(code ?? string.Empty, state ?? string.Empty, cancellationToken)
                .ConfigureAwait(false);
            return Content(
                BuildOAuthHtml(true, $"Connected MyAnimeList account <strong>{WebUtility.HtmlEncode(status.MalUsername)}</strong>! You can close this window and return to Jellyfin."),
                "text/html");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to complete MAL OAuth callback");
            return Content(
                BuildOAuthHtml(false, $"OAuth login failed: {WebUtility.HtmlEncode(ex.Message)}"),
                "text/html");
        }
    }

    [HttpPost("Auth/Complete")]
    [Authorize]
    public async Task<ActionResult<UserMalAccountStatusDto>> CompleteOAuthManual(
        [FromBody] CompleteOAuthRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var code = request.Code?.Trim();
        var state = request.State?.Trim();

        if (!string.IsNullOrWhiteSpace(request.CallbackUrl))
        {
            if (!Uri.TryCreate(request.CallbackUrl.Trim(), UriKind.Absolute, out var uri))
            {
                return BadRequest(new { error = "Invalid callback URL. Copy the full URL from the popup address bar." });
            }

            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            if (query.TryGetValue("code", out var parsedCode))
            {
                code = parsedCode.ToString();
            }

            if (query.TryGetValue("state", out var parsedState))
            {
                state = parsedState.ToString();
            }
        }

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
        {
            return BadRequest(new { error = "Could not find both 'code' and 'state' in the callback URL." });
        }

        try
        {
            var status = await _malListService.CompleteOAuthFlowAsync(code, state, cancellationToken)
                .ConfigureAwait(false);
            return Ok(status);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed manual MAL OAuth completion");
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("Account")]
    [Authorize]
    public async Task<ActionResult> UnlinkAccount([FromQuery] Guid? userId = null)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        _malListService.UnlinkAccount(targetUserId);
        return Ok(new { unlinked = true });
    }

    [HttpGet("List")]
    [Authorize]
    public async Task<ActionResult<MalListQueryResultDto>> GetMalList(
        [FromQuery] bool hideInLibrary = false,
        [FromQuery] bool onlyInLibrary = false,
        [FromQuery] string? status = null,
        [FromQuery] string? mediaType = null,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = "updated_desc",
        [FromQuery] bool refresh = false,
        [FromQuery] Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        try
        {
            var accountStatus = _malListService.GetAccountStatus(targetUserId);
            if (!accountStatus.IsLinked)
            {
                return NotFound(new { error = "No MyAnimeList account is linked for this user." });
            }

            var entries = await _malListService.GetAnimeListForUserAsync(targetUserId, refresh, cancellationToken)
                .ConfigureAwait(false);
            var candidates = _libraryMatcher.GetLibraryCandidates(targetUserId);
            var matchMap = _libraryMatcher.MatchEntries(entries, candidates);

            // Auto-update any pending/approved requests that are now present in the Jellyfin library.
            var inLibraryMalIds = matchMap.Where(kv => kv.Value.IsInLibrary).Select(kv => kv.Key);
            _requestRepository.MarkAvailableForMalIds(inLibraryMalIds);

            var requestMap = _requestRepository.GetLatestByMalIdMap();

            var combined = new List<MalLibraryItemDto>(entries.Count);
            var inLibraryCount = 0;

            foreach (var entry in entries)
            {
                var node = entry.Node;
                var match = matchMap.TryGetValue(node.Id, out var m)
                    ? m
                    : new LibraryMatchResult { IsInLibrary = false };

                if (match.IsInLibrary)
                {
                    inLibraryCount++;
                }

                requestMap.TryGetValue(node.Id, out var existingRequest);

                combined.Add(new MalLibraryItemDto
                {
                    MalId = node.Id,
                    Title = node.Title,
                    EnglishTitle = node.AlternativeTitles?.En,
                    JapaneseTitle = node.AlternativeTitles?.Ja,
                    PictureUrl = node.MainPicture?.Large ?? node.MainPicture?.Medium,
                    MediaType = node.MediaType,
                    NumEpisodes = node.NumEpisodes,
                    Year = LibraryMatcherService.ExtractMalYear(node),
                    MalMeanScore = node.Mean,
                    ListStatus = entry.ListStatus?.Status ?? string.Empty,
                    UserScore = entry.ListStatus?.Score ?? 0,
                    EpisodesWatched = entry.ListStatus?.NumEpisodesWatched ?? 0,
                    ListUpdatedAt = entry.ListStatus?.UpdatedAt,
                    Genres = node.Genres.Select(g => g.Name).ToList(),
                    LibraryMatch = match,
                    Request = existingRequest != null ? AnimeRequestDto.FromEntity(existingRequest) : null,
                });
            }

            IEnumerable<MalLibraryItemDto> filtered = combined;

            if (hideInLibrary)
            {
                filtered = filtered.Where(i => !i.LibraryMatch.IsInLibrary);
            }
            else if (onlyInLibrary)
            {
                filtered = filtered.Where(i => i.LibraryMatch.IsInLibrary);
            }

            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(i => string.Equals(i.ListStatus, status.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(mediaType) && !string.Equals(mediaType, "all", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(i => string.Equals(i.MediaType, mediaType.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                filtered = filtered.Where(i =>
                    i.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (i.EnglishTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (i.JapaneseTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            filtered = (sort ?? "updated_desc").ToLowerInvariant() switch
            {
                "title_asc" => filtered.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase),
                "title_desc" => filtered.OrderByDescending(i => i.Title, StringComparer.OrdinalIgnoreCase),
                "score_desc" => filtered.OrderByDescending(i => i.UserScore).ThenByDescending(i => i.MalMeanScore ?? 0),
                "score_asc" => filtered.OrderBy(i => i.UserScore).ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase),
                "mean_desc" => filtered.OrderByDescending(i => i.MalMeanScore ?? 0),
                "year_desc" => filtered.OrderByDescending(i => i.Year ?? 0),
                _ => filtered.OrderByDescending(i => i.ListUpdatedAt ?? DateTime.MinValue),
            };

            var finalList = filtered.ToList();
            return Ok(new MalListQueryResultDto
            {
                MalUsername = accountStatus.MalUsername,
                TotalCount = combined.Count,
                InLibraryCount = inLibraryCount,
                MissingCount = combined.Count - inLibraryCount,
                FilteredCount = finalList.Count,
                LastSyncedUtc = _malListService.GetAccountStatus(targetUserId).LastSyncedUtc,
                Items = finalList,
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to query MAL list for user {UserId}", targetUserId);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
    }

    [HttpGet("Requests")]
    [Authorize]
    public async Task<ActionResult<List<AnimeRequestDto>>> GetRequests([FromQuery] bool all = false)
    {
        var userId = await GetCurrentUserIdAsync().ConfigureAwait(false);
        if (userId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        var isAdmin = IsCallerAdmin(userId);
        return Ok(_requestService.GetRequests(userId, isAdmin && all));
    }

    [HttpPost("Requests")]
    [Authorize]
    public async Task<ActionResult<AnimeRequestDto>> CreateRequest(
        [FromBody] CreateAnimeRequestDto dto,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetCurrentUserIdAsync().ConfigureAwait(false);
        if (userId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        try
        {
            var user = _userManager.GetUserById(userId);
            var username = user?.Username ?? User.Identity?.Name ?? userId.ToString();
            var created = await _requestService.CreateRequestAsync(userId, username, dto, cancellationToken)
                .ConfigureAwait(false);
            return Ok(created);
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("Requests/{requestId:guid}/Status")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<AnimeRequestDto> UpdateRequestStatus(
        [FromRoute] Guid requestId,
        [FromBody] UpdateAnimeRequestStatusDto dto)
    {
        var updated = _requestService.UpdateStatus(requestId, dto.Status, dto.Notes);
        if (updated == null)
        {
            return NotFound(new { error = "Anime request not found." });
        }

        return Ok(updated);
    }

    [HttpDelete("Requests/{requestId:guid}")]
    [Authorize]
    public async Task<ActionResult> DeleteRequest([FromRoute] Guid requestId)
    {
        var userId = await GetCurrentUserIdAsync().ConfigureAwait(false);
        if (userId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        try
        {
            var deleted = _requestService.DeleteRequest(requestId, userId, IsCallerAdmin(userId));
            if (!deleted)
            {
                return NotFound(new { error = "Anime request not found." });
            }

            return Ok(new { deleted = true });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
    }

    [HttpPost("TestClient")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult> TestMalClientId(
        [FromBody] TestMalClientRequestDto? request = null,
        CancellationToken cancellationToken = default)
    {
        var (success, statusCode, message) = await _malApiClient
            .TestClientIdAsync(request?.ClientId, cancellationToken)
            .ConfigureAwait(false);

        return Ok(new { success, statusCode, message });
    }

    [HttpPost("Jellyseerr/Test")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult<JellyseerrTestResultDto>> TestJellyseerr(CancellationToken cancellationToken = default)
    {
        var result = await _jellyseerrClient.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }

    [HttpGet("Sync/Status")]
    [Authorize]
    public ActionResult<ScoreSyncStatusDto> GetScoreSyncStatus()
    {
        return Ok(_scoreSyncService.GetStatus());
    }

    [HttpPost("Sync/Scores")]
    [Authorize]
    public async Task<ActionResult<ScoreSyncSummaryDto>> SyncScores(
        [FromBody] ScoreSyncRequestDto? request = null,
        [FromQuery] Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        try
        {
            var summary = await _scoreSyncService.SyncUserAsync(
                targetUserId,
                dryRun: request?.DryRun ?? false,
                directionOverride: request?.Direction,
                conflictStrategyOverride: request?.ConflictStrategy,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return Ok(summary);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Score sync failed for user {UserId}", targetUserId);
            return BadRequest(new { error = ex.Message });
        }
    }

    protected async Task<Guid> ResolveTargetUserIdAsync(Guid? requestedUserId)
    {
        var currentUserId = await GetCurrentUserIdAsync().ConfigureAwait(false);
        if (requestedUserId.HasValue && requestedUserId.Value != Guid.Empty && IsCallerAdmin(currentUserId))
        {
            return requestedUserId.Value;
        }

        return currentUserId;
    }

    protected async Task<Guid> GetCurrentUserIdAsync()
    {
        var claimValue = User.FindFirst("Jellyfin-UserId")?.Value
            ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("sub")?.Value;

        if (Guid.TryParse(claimValue, out var id) && id != Guid.Empty)
        {
            return id;
        }

        // Fallback: resolve session from Authorization: MediaBrowser Token="..." or X-Emby-Token
        var token = Request.Headers["X-Emby-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(token))
        {
            var authHeader = Request.Headers.Authorization.FirstOrDefault()
                ?? Request.Headers["X-Emby-Authorization"].FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(authHeader))
            {
                var match = MediaBrowserTokenRegex().Match(authHeader);
                if (match.Success)
                {
                    token = match.Groups[1].Value;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            var session = await _sessionManager.GetSessionByAuthenticationToken(token, null, null).ConfigureAwait(false);
            if (session != null && session.UserId != Guid.Empty)
            {
                return session.UserId;
            }
        }

        return Guid.Empty;
    }

    protected bool IsCallerAdmin(Guid userId)
    {
        if (User.IsInRole("Administrator")
            || string.Equals(User.FindFirst("Jellyfin-IsAdministrator")?.Value, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (userId != Guid.Empty)
        {
            var user = _userManager.GetUserById(userId);
            if (user != null && user.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"Token=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MediaBrowserTokenRegex();

    public sealed class TestMalClientRequestDto
    {
        public string? ClientId { get; set; }
    }

    public sealed class CompleteOAuthRequestDto
    {
        public string? CallbackUrl { get; set; }

        public string? Code { get; set; }

        public string? State { get; set; }
    }

    private static string BuildOAuthHtml(bool success, string messageHtml)
    {
        var color = success ? "#22c55e" : "#ef4444";
        var title = success ? "MyAnimeList Connected" : "MyAnimeList Connection Failed";
        return $$"""
               <!DOCTYPE html>
               <html lang="en">
               <head>
                   <meta charset="utf-8" />
                   <meta name="viewport" content="width=device-width, initial-scale=1" />
                   <title>{{title}}</title>
                   <style>
                       body { font-family: system-ui, sans-serif; background: #101010; color: #f3f4f6; display: flex; align-items: center; justify-content: center; min-height: 100vh; margin: 0; }
                       .card { background: #1c1c1e; border: 1px solid #2e2e32; border-radius: 12px; padding: 28px 32px; max-width: 480px; text-align: center; box-shadow: 0 12px 32px rgba(0,0,0,0.45); }
                       h1 { color: {{color}}; font-size: 1.4rem; margin-top: 0; }
                       p { line-height: 1.5; color: #d1d5db; }
                       button { margin-top: 16px; background: #00a4dc; color: #fff; border: 0; border-radius: 8px; padding: 10px 20px; font-size: 0.95rem; cursor: pointer; }
                   </style>
               </head>
               <body>
                   <div class="card">
                       <h1>{{title}}</h1>
                       <p>{{messageHtml}}</p>
                       <button onclick="window.close()">Close Window</button>
                   </div>
               </body>
               </html>
               """;
    }
}
