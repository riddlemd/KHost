using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Media;
using System.Collections.Concurrent;
using KHost.DataAccess.Repositories;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services;

public class MediaAcquisitionService : BaseService, IMediaAcquisitionService
{
    private readonly INightLog? _nightLog;
    private readonly IMediaRepository _repository;
    private readonly IMediaService _mediaService;
    private readonly IOptionsMonitor<ServiceOptions> _options;
    private readonly IDownloadsService _downloadsService;

    // Rows whose file is being fetched again: they already have history, so a cancel puts them back
    // to NotDownloaded instead of deleting them as it does a first download.
    private readonly ConcurrentDictionary<Guid, byte> _refetching = new();

    // Around each find-or-create, so two imports of one path at once share one row: the second
    // would otherwise miss it too and its create break the unique path index.
    private readonly SemaphoreSlim _importLock = new(1, 1);

    public MediaAcquisitionService(
        ILogger<MediaAcquisitionService> logger,
        IMediaRepository repository,
        IMediaService mediaService,
        IOptionsMonitor<ServiceOptions> options,
        IDownloadsService downloadsService,
        INightLog? nightLog = null)
        : base(logger)
    {
        _nightLog = nightLog;
        _repository = repository;
        _mediaService = mediaService;
        _options = options;
        _downloadsService = downloadsService;
    }

    // Re-read on every access (not cached at construction) so a settings-page edit applies
    // without a restart, same as any other IOptionsMonitor-backed value.
    public string MediaDirectory
    {
        get
        {
            var configured = _options.CurrentValue.MediaDirectory;
            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "karaoke")
                : configured.Trim();
        }
    }

    public async Task<Guid> ImportAsync(MediaImportRequest request)
    {
        await _importLock.WaitAsync();
        try
        {
            return await FindOrImportAsync(request);
        }
        finally
        {
            _importLock.Release();
        }
    }

    public async Task<ImportTicket> BeginImportAsync(MediaImportRequest request)
    {
        await _importLock.WaitAsync();
        try
        {
            return await FindOrBeginImportAsync(request);
        }
        finally
        {
            _importLock.Release();
        }
    }

    /// <summary>Moves a row whose file was removed back into Downloading, with its Downloads entry, so
    /// its provider can fetch it again and settle it as for any import.</summary>
    /// <remarks>Only a row still <see cref="MediaStatus.NotDownloaded"/> when read again under the import
    /// lock moves; any other (including one a second caller holds a stale copy of) gets the ticket of
    /// the download already under way, and <c>Started</c> false so no second fetch begins.</remarks>
    internal async Task<(ImportTicket Ticket, bool Started)> TryBeginRefetchAsync(Media media)
    {
        await _importLock.WaitAsync();
        try
        {
            return await BeginRefetchLockedAsync(media);
        }
        finally
        {
            _importLock.Release();
        }
    }

    internal async Task<ImportTicket> BeginRefetchAsync(Media media) => (await TryBeginRefetchAsync(media)).Ticket;

    private async Task<(ImportTicket Ticket, bool Started)> BeginRefetchLockedAsync(Media media)
    {
        // Two queueings of one song each read the row before either moved it (a double tap): read
        // again here, under the lock, the store says whether the other already did.
        var current = await _mediaService.ReadAsync(media.Id) ?? media;

        if (current.Status != MediaStatus.NotDownloaded)
            return (new ImportTicket { MediaId = media.Id, Cancellation = current.Status.IsAcquiring()
                ? _downloadsService.TokenForInFlight(media.Id, media.Title, media.Artist, media.Source)
                : CancellationToken.None }, false);

        media.Status = MediaStatus.Downloading;
        current.Status = MediaStatus.Downloading;
        _refetching[media.Id] = 0;
        var token = _downloadsService.Register(media.Id, media.Title, media.Artist, media.Source);
        await _mediaService.UpdateAsync(current);

        return (new ImportTicket { MediaId = media.Id, Cancellation = token }, true);
    }

    public Task ReportDownloadProgressAsync(Guid mediaId, double fraction)
    {
        _downloadsService.ReportProgress(mediaId, fraction);
        return Task.CompletedTask;
    }

    public Task ReportDownloadProgressAsync(Guid mediaId, long bytesReceived, long? totalBytes)
    {
        _downloadsService.ReportProgress(mediaId, bytesReceived, totalBytes);
        return Task.CompletedTask;
    }

    // A settled row (Ready/Broken) has nothing left to cancel; an in-flight one reuses its
    // registered source rather than handing out a second, unreachable one for the same download.
    private CancellationToken TokenFor(Media media, MediaImportRequest request) => media.Status.IsAcquiring()
        ? _downloadsService.TokenForInFlight(media.Id, request.Title, request.Artist, request.Source)
        : CancellationToken.None;

    public async Task BeginProcessingAsync(Guid mediaId)
    {
        var media = await _mediaService.ReadAsync(mediaId);

        // The download entry is deliberately untouched: processing is the download's second phase,
        // so the entry stays Downloading until one of the settles resolves it.
        if (media is null || media.Status != MediaStatus.Downloading)
            return;

        media.Status = MediaStatus.Processing;

        // The row and its download entry move together, which is this service's whole job. The entry
        // stays Downloading and carries the phase, so the page reads which half a percentage measures.
        _downloadsService.ReportPhase(mediaId, DownloadPhase.Processing);

        await _mediaService.UpdateAsync(media);
    }

    public Task CompleteImportAsync(Guid mediaId) => SettleAsync(mediaId, MediaStatus.Ready, DownloadState.Completed);

    public Task FailImportAsync(Guid mediaId, string? reason = null)
    {
        _nightLog?.Record(new NightEvent { Kind = NightEventKind.DownloadFailed, MediaId = mediaId, Note = reason });

        return SettleAsync(mediaId, MediaStatus.Broken, DownloadState.Failed, reason);
    }

    public async Task DiscardImportAsync(Guid mediaId)
    {
        // A no-op if the host already cancelled it from the Downloads page: CancelAsync there
        // settles the entry itself, and this call has nothing left to find.
        _downloadsService.Settle(mediaId, DownloadState.Cancelled);

        var media = await _mediaService.ReadAsync(mediaId);

        var refetch = _refetching.TryRemove(mediaId, out _);

        // Ready and Broken rows are never deleted here. Only one still in flight, in either phase, is.
        if (media is null || !media.Status.IsAcquiring())
            return;

        if (refetch && !File.Exists(media.FilePath))
        {
            media.Status = MediaStatus.NotDownloaded;
            await _mediaService.UpdateAsync(media);
            return;
        }

        // The file is what the status stood in for, and the host can just look. A row whose file
        // outlived the cancel stays, since deleting it would leave an orphan the scan would reimport.
        if (File.Exists(media.FilePath))
        {
            Logger.LogWarning("Keeping media {MediaId} as Broken: {FilePath} outlived the cancel", mediaId, media.FilePath);

            media.Status = MediaStatus.Broken;
            await _mediaService.UpdateAsync(media);

            return;
        }

        await _mediaService.DeleteAsync(mediaId);
    }

    private async Task<Guid> FindOrImportAsync(MediaImportRequest request)
    {
        var existing = await _repository.FindByFilePathAsync(request.FilePath);
        if (existing is not null)
        {
            // The file is back where the row expects it, so the row is playable again.
            if (existing.Status == MediaStatus.NotDownloaded && File.Exists(existing.FilePath))
            {
                existing.Status = MediaStatus.Ready;
                await _mediaService.UpdateAsync(existing);
            }

            return existing.Id;
        }

        var created = await _mediaService.CreateAsync(NewRow(request, MediaStatus.Ready));

        return created.Id;
    }

    private async Task<ImportTicket> FindOrBeginImportAsync(MediaImportRequest request)
    {
        var existing = await _repository.FindByFilePathAsync(request.FilePath);
        if (existing is not null)
        {
            // A provider fetching a removed file through its usual path gets the same row back, in flight.
            if (existing.Status == MediaStatus.NotDownloaded)
                return (await BeginRefetchLockedAsync(existing)).Ticket;

            return new ImportTicket { MediaId = existing.Id, Cancellation = TokenFor(existing, request) };
        }

        var created = await _mediaService.CreateAsync(NewRow(request, MediaStatus.Downloading));

        var token = _downloadsService.Register(created.Id, request.Title, request.Artist, request.Source);

        return new ImportTicket { MediaId = created.Id, Cancellation = token };
    }

    private async Task SettleAsync(Guid mediaId, MediaStatus status, DownloadState downloadState, string? reason = null)
    {
        _downloadsService.Settle(mediaId, downloadState, reason);

        var media = await _mediaService.ReadAsync(mediaId);
        if (media is null)
        {
            Logger.LogWarning("Cannot set media {MediaId} to {Status}: no such row", mediaId, status);
            return;
        }

        _refetching.TryRemove(mediaId, out _);

        // A row the host keeps for its provider to fetch again is retried on its next queue rather
        // than left Broken, which only a host could undo.
        media.Status = status == MediaStatus.Broken && media.HasFileLifetime() && !File.Exists(media.FilePath)
            ? MediaStatus.NotDownloaded
            : status;

        // BaseRepositoryService.UpdateAsync announces the change itself.
        await _mediaService.UpdateAsync(media);
    }

    /// <summary>The library row a provider's import request describes, in <paramref name="status"/>.</summary>
    private static Media NewRow(MediaImportRequest request, MediaStatus status) => new()
    {
        FilePath = request.FilePath,
        Title = request.Title,
        Artist = request.Artist,
        Duration = request.Duration,
        Notes = request.Notes,
        Format = Path.GetExtension(request.FilePath).TrimStart('.').ToUpperInvariant(),
        Source = request.Source,
        SourceKey = request.SourceKey,
        IsEphemeral = request.IsEphemeral,
        IsSingleUse = request.IsSingleUse,
        Status = status,
        DateAdded = DateTime.UtcNow,
    };

    public sealed class ServiceOptions
    {
        public const string SectionName = "Plugins";

        /// <summary>Blank/null means "use the user-profile default".</summary>
        public string? MediaDirectory { get; set; }
    }
}
