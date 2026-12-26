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
    private readonly ManualMatchRepository _manualMatchRepository;
    private readonly IJellyseerrClient _jellyseerrClient;
    private readonly ScoreSyncService _scoreSyncService;
    private readonly IRatingsPluginBridge _ratingsBridge;
    private readonly IUserManager _userManager;
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<MyAnimeListController> _logger;

    public MyAnimeListController(
        MalListService malListService,
        IMalApiClient malApiClient,
        LibraryMatcherService libraryMatcher,
        AnimeRequestService requestService,
        AnimeRequestRepository requestRepository,
        ManualMatchRepository manualMatchRepository,
        IJellyseerrClient jellyseerrClient,
        ScoreSyncService scoreSyncService,
        IRatingsPluginBridge ratingsBridge,
        IUserManager userManager,
        ISessionManager sessionManager,
        ILogger<MyAnimeListController> logger)
    {
        _malListService = malListService;
        _malApiClient = malApiClient;
        _libraryMatcher = libraryMatcher;
        _requestService = requestService;
        _requestRepository = requestRepository;
        _manualMatchRepository = manualMatchRepository;
        _jellyseerrClient = jellyseerrClient;
        _scoreSyncService = scoreSyncService;
        _ratingsBridge = ratingsBridge;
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
        [FromQuery] string? libraryFilter = null,
        [FromQuery] bool hideInLibrary = false,
        [FromQuery] bool onlyInLibrary = false,
        [FromQuery] string? status = null,
        [FromQuery] string? mediaType = null,
        [FromQuery] string? nsfw = "hide",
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

            // Always request nsfw=true from MAL API when the user wants to view all or only NSFW entries
            // so switching NSFW filter works immediately without requiring a separate settings toggle.
            var needsNsfwFetch = !string.Equals(nsfw?.Trim(), "hide", StringComparison.OrdinalIgnoreCase)
                || (Plugin.Instance?.Configuration.IncludeNsfw ?? false);

            var entries = await _malListService.GetAnimeListForUserAsync(
                targetUserId,
                refresh,
                cancellationToken,
                includeNsfwOverride: needsNsfwFetch).ConfigureAwait(false);

            var candidates = _libraryMatcher.GetLibraryCandidates(targetUserId);
            var matchMap = _libraryMatcher.MatchEntries(entries, candidates);

            // Auto-update any pending/approved requests that are now present in the Jellyfin library.
            var inLibraryMalIds = matchMap.Where(kv => kv.Value.IsInLibrary).Select(kv => kv.Key);
            _requestRepository.MarkAvailableForMalIds(inLibraryMalIds);

            var requestMap = _requestRepository.GetLatestByMalIdMap();

            var combined = new List<MalLibraryItemDto>(entries.Count);
            var inLibraryCount = 0;
            var nsfwCount = 0;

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

                var genres = node.Genres.Select(g => g.Name).ToList();
                var isNsfw = MalListFilterHelper.IsNsfwAnime(node.Nsfw, genres);
                if (isNsfw)
                {
                    nsfwCount++;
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
                    Genres = genres,
                    Nsfw = node.Nsfw,
                    IsNsfw = isNsfw,
                    LibraryMatch = match,
                    Request = existingRequest != null ? AnimeRequestDto.FromEntity(existingRequest) : null,
                });
            }

            var finalList = MalListFilterHelper.ApplyFiltersAndSort(
                combined,
                libraryFilter: libraryFilter,
                hideInLibrary: hideInLibrary,
                onlyInLibrary: onlyInLibrary,
                status: status,
                mediaType: mediaType,
                nsfwFilter: nsfw,
                search: search,
                sort: sort);

            return Ok(new MalListQueryResultDto
            {
                MalUsername = accountStatus.MalUsername,
                TotalCount = combined.Count,
                InLibraryCount = inLibraryCount,
                MissingCount = combined.Count - inLibraryCount,
                FilteredCount = finalList.Count,
                NsfwCount = nsfwCount,
                StatusCounts = MalListFilterHelper.ComputeStatusCounts(combined),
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

    [HttpGet("Libraries")]
    [Authorize]
    public async Task<ActionResult<List<JellyfinLibraryFolderDto>>> GetUserLibraries([FromQuery] Guid? userId = null)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        return Ok(_libraryMatcher.GetUserLibraries(targetUserId));
    }

    [HttpGet("Library/Search")]
    [Authorize]
    public async Task<ActionResult<List<LibrarySearchItemDto>>> SearchJellyfinLibrary(
        [FromQuery] string? q = null,
        [FromQuery] int limit = 25,
        [FromQuery] Guid? userId = null)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        return Ok(_libraryMatcher.SearchLibraryCandidates(targetUserId, q, limit));
    }

    [HttpGet("Matches")]
    [Authorize]
    public ActionResult<List<ManualMatchRecord>> GetManualMatches()
    {
        return Ok(_manualMatchRepository.GetAll());
    }

    [HttpPost("Matches")]
    [Authorize]
    public async Task<ActionResult<ManualMatchRecord>> SetManualMatch(
        [FromBody] SetManualMatchRequestDto request,
        [FromQuery] Guid? userId = null)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        if (request.MalId <= 0 || request.JellyfinItemId == Guid.Empty)
        {
            return BadRequest(new { error = "Both malId and jellyfinItemId are required." });
        }

        var candidate = _libraryMatcher
            .GetLibraryCandidates(targetUserId)
            .FirstOrDefault(c => c.ItemId == request.JellyfinItemId);

        if (candidate == null)
        {
            return NotFound(new { error = "Selected Jellyfin library item was not found." });
        }

        var saved = _manualMatchRepository.SetMatch(request.MalId, candidate.ItemId, candidate.Name);
        _requestRepository.MarkAvailableForMalIds([request.MalId]);
        return Ok(saved);
    }

    [HttpDelete("Matches/{malId:int}")]
    [Authorize]
    public ActionResult DeleteManualMatch([FromRoute] int malId)
    {
        var removed = _manualMatchRepository.RemoveMatch(malId);
        return Ok(new { removed, malId });
    }

    [HttpGet("LibraryNotOnMal")]
    [Authorize]
    public async Task<ActionResult<LibraryNotOnMalQueryResultDto>> GetLibraryNotOnMal(
        [FromQuery] Guid? libraryId = null,
        [FromQuery] bool onlyAnimeGenre = false,
        [FromQuery] string? mediaType = "all",
        [FromQuery] string? watched = "all",
        [FromQuery] string? search = null,
        [FromQuery] string? sort = "title_asc",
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

            // Include NSFW when fetching MAL list so NSFW titles in Jellyfin aren't falsely flagged as missing from MAL.
            var malEntries = await _malListService.GetAnimeListForUserAsync(
                targetUserId,
                refresh,
                cancellationToken,
                includeNsfwOverride: true).ConfigureAwait(false);

            var candidates = _libraryMatcher.GetLibraryCandidates(targetUserId, libraryId);
            var unmatched = _libraryMatcher.FindLibraryItemsNotInMal(malEntries, candidates);

            var projected = unmatched.Select(c =>
            {
                var probeMatch = new LibraryMatchResult
                {
                    IsInLibrary = true,
                    JellyfinItemId = c.ItemId,
                    TmdbId = c.ProviderIds.TryGetValue("Tmdb", out var t) ? t : null,
                    ImdbId = c.ProviderIds.TryGetValue("Imdb", out var im) ? im : null,
                    AniDbId = c.ProviderIds.TryGetValue("AniDb", out var ad) ? ad : null,
                };
                var ratingRecord = _ratingsBridge.GetUserRating(targetUserId, probeMatch);

                return new LibraryNotOnMalItemDto
                {
                    ItemId = c.ItemId,
                    Name = c.Name,
                    OriginalTitle = c.OriginalTitle,
                    MediaType = c.MediaType,
                    ProductionYear = c.ProductionYear,
                    SeasonCount = c.SeasonNumbers.Count > 0 ? c.SeasonNumbers.Count : null,
                    Genres = c.Genres,
                    IsPlayed = c.IsPlayed,
                    JellyfinRating = ratingRecord?.Rating ?? c.NativeUserRating,
                    ProviderMalId = LibraryMatcherService.ExtractProviderMalId(c),
                };
            }).ToList();

            IEnumerable<LibraryNotOnMalItemDto> filtered = projected;

            if (onlyAnimeGenre)
            {
                filtered = filtered.Where(i =>
                    i.Genres.Any(g =>
                        g.Equals("Anime", StringComparison.OrdinalIgnoreCase)
                        || g.Equals("Animation", StringComparison.OrdinalIgnoreCase)));
            }

            if (!string.IsNullOrWhiteSpace(mediaType) && !string.Equals(mediaType.Trim(), "all", StringComparison.OrdinalIgnoreCase))
            {
                var mt = mediaType.Trim();
                filtered = filtered.Where(i => string.Equals(i.MediaType, mt, StringComparison.OrdinalIgnoreCase));
            }

            filtered = (watched ?? "all").Trim().ToLowerInvariant() switch
            {
                "watched" => filtered.Where(i => i.IsPlayed),
                "unwatched" => filtered.Where(i => !i.IsPlayed),
                _ => filtered,
            };

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                filtered = filtered.Where(i =>
                    i.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (i.OriginalTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            filtered = (sort ?? "title_asc").Trim().ToLowerInvariant() switch
            {
                "title_desc" => filtered.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase),
                "year_desc" => filtered.OrderByDescending(i => i.ProductionYear ?? 0).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                "rating_desc" => filtered.OrderByDescending(i => i.JellyfinRating ?? 0).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                _ => filtered.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            };

            var finalItems = filtered.ToList();
            return Ok(new LibraryNotOnMalQueryResultDto
            {
                MalUsername = accountStatus.MalUsername,
                OAuthConnected = accountStatus.OAuthConnected,
                TotalLibraryItems = candidates.Count,
                MatchedOnMalCount = candidates.Count - unmatched.Count,
                NotOnMalCount = unmatched.Count,
                FilteredCount = finalItems.Count,
                Items = finalItems,
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to compute library items not on MAL for user {UserId}", targetUserId);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
    }

    [HttpGet("Search")]
    [Authorize]
    public async Task<ActionResult<List<MalSearchItemDto>>> SearchMalAnime(
        [FromQuery] string q,
        [FromQuery] int limit = 6,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return Ok(new List<MalSearchItemDto>());
        }

        try
        {
            var nodes = await _malApiClient.SearchAnimeAsync(q, limit, includeNsfw: true, cancellationToken)
                .ConfigureAwait(false);

            var results = nodes.Select(n => new MalSearchItemDto
            {
                MalId = n.Id,
                Title = n.Title,
                EnglishTitle = n.AlternativeTitles?.En,
                PictureUrl = n.MainPicture?.Medium ?? n.MainPicture?.Large,
                MediaType = n.MediaType,
                NumEpisodes = n.NumEpisodes,
                Year = LibraryMatcherService.ExtractMalYear(n),
                MeanScore = n.Mean,
                IsNsfw = MalListFilterHelper.IsNsfwAnime(n.Nsfw, n.Genres.Select(g => g.Name)),
            }).ToList();

            return Ok(results);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "MAL search failed for query {Query}", q);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
    }

    [HttpPost("LibraryNotOnMal/Add")]
    [Authorize]
    public async Task<ActionResult> AddLibraryItemToMal(
        [FromBody] AddToMalListRequestDto request,
        [FromQuery] Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var targetUserId = await ResolveTargetUserIdAsync(userId).ConfigureAwait(false);
        if (targetUserId == Guid.Empty)
        {
            return Unauthorized(new { error = "Could not determine Jellyfin user." });
        }

        if (request.MalId <= 0)
        {
            return BadRequest(new { error = "A valid MAL ID is required." });
        }

        try
        {
            var updated = await _malListService.AddOrUpdateAnimeAsync(
                targetUserId,
                request.MalId,
                request.Status,
                request.Score,
                cancellationToken).ConfigureAwait(false);

            return Ok(new
            {
                added = true,
                malId = request.MalId,
                status = updated.Status,
                score = updated.Score,
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to add MAL anime {MalId} for user {UserId}", request.MalId, targetUserId);
            return BadRequest(new { error = ex.Message });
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
