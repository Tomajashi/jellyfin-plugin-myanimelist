using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Coordinates built-in anime requests and optional forwarding to Jellyseerr / Overseerr.
/// </summary>
public class AnimeRequestService
{
    private readonly AnimeRequestRepository _repository;
    private readonly IJellyseerrClient _jellyseerrClient;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly ILogger<AnimeRequestService> _logger;

    public AnimeRequestService(
        AnimeRequestRepository repository,
        IJellyseerrClient jellyseerrClient,
        ILogger<AnimeRequestService> logger)
        : this(repository, jellyseerrClient, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), logger)
    {
    }

    public AnimeRequestService(
        AnimeRequestRepository repository,
        IJellyseerrClient jellyseerrClient,
        Func<PluginConfiguration> configProvider,
        ILogger<AnimeRequestService> logger)
    {
        _repository = repository;
        _jellyseerrClient = jellyseerrClient;
        _configProvider = configProvider;
        _logger = logger;
    }

    public List<AnimeRequestDto> GetRequests(Guid userId, bool isAdmin)
    {
        var list = isAdmin ? _repository.GetAll() : _repository.GetByUser(userId);
        return list.Select(AnimeRequestDto.FromEntity).ToList();
    }

    public async Task<AnimeRequestDto> CreateRequestAsync(
        Guid userId,
        string username,
        CreateAnimeRequestDto dto,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (dto.MalId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dto), "MalId must be positive.");
        }

        if (string.IsNullOrWhiteSpace(dto.Title))
        {
            throw new ArgumentException("Title is required.", nameof(dto));
        }

        // Prevent duplicate active requests for the same MAL ID.
        var existing = _repository.GetActiveByMalId(dto.MalId);
        if (existing != null)
        {
            return AnimeRequestDto.FromEntity(existing);
        }

        var cfg = _configProvider();
        var request = new AnimeRequest
        {
            Id = Guid.NewGuid(),
            MalId = dto.MalId,
            Title = dto.Title.Trim(),
            EnglishTitle = string.IsNullOrWhiteSpace(dto.EnglishTitle) ? null : dto.EnglishTitle.Trim(),
            MediaType = string.IsNullOrWhiteSpace(dto.MediaType) ? "tv" : dto.MediaType.Trim(),
            PictureUrl = dto.PictureUrl,
            Year = dto.Year,
            RequestedByUserId = userId,
            RequestedByUsername = string.IsNullOrWhiteSpace(username) ? userId.ToString() : username,
            Status = cfg.AutoApproveBuiltInRequests ? AnimeRequestStatus.Approved : AnimeRequestStatus.Pending,
            Notes = dto.Notes,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        };

        if (_jellyseerrClient.IsConfigured)
        {
            try
            {
                var outcome = await _jellyseerrClient.SearchAndRequestAsync(
                    request.Title,
                    request.EnglishTitle,
                    request.MediaType,
                    request.Year,
                    cancellationToken).ConfigureAwait(false);

                request.ExternalTmdbId = outcome.TmdbId;
                if (outcome.Success)
                {
                    request.ExternalProvider = "Jellyseerr";
                    request.ExternalRequestId = outcome.ExternalRequestId;
                    request.Status = outcome.AlreadyAvailable
                        ? AnimeRequestStatus.Available
                        : AnimeRequestStatus.SubmittedToSeerr;
                    request.Notes = AppendNote(request.Notes, outcome.Message);
                }
                else
                {
                    request.Notes = AppendNote(request.Notes, outcome.Message);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to forward MAL request {MalId} to Jellyseerr; keeping in built-in queue", dto.MalId);
                request.Notes = AppendNote(request.Notes, $"Jellyseerr forwarding failed: {ex.Message}");
            }
        }

        var saved = _repository.Upsert(request);
        return AnimeRequestDto.FromEntity(saved);
    }

    public AnimeRequestDto? UpdateStatus(Guid requestId, AnimeRequestStatus status, string? notes = null)
    {
        var existing = _repository.GetById(requestId);
        if (existing == null)
        {
            return null;
        }

        existing.Status = status;
        if (!string.IsNullOrWhiteSpace(notes))
        {
            existing.Notes = notes.Trim();
        }

        var updated = _repository.Upsert(existing);
        return AnimeRequestDto.FromEntity(updated);
    }

    public bool DeleteRequest(Guid requestId, Guid callerUserId, bool isAdmin)
    {
        var existing = _repository.GetById(requestId);
        if (existing == null)
        {
            return false;
        }

        if (!isAdmin && existing.RequestedByUserId != callerUserId)
        {
            throw new UnauthorizedAccessException("You can only cancel your own anime requests.");
        }

        return _repository.Delete(requestId);
    }

    private static string AppendNote(string? existing, string addition)
    {
        if (string.IsNullOrWhiteSpace(existing))
        {
            return addition;
        }

        return $"{existing.Trim()} | {addition}";
    }
}
