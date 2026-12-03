using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Visualisations;
using KHost.Domain.Services;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

public partial class SingerPerformanceHistoryDialog
{
    private const string _rootClassName = "kh-singer-performance-history-dialog";

    [Parameter] public Guid UserId { get; set; }

    [Inject] private IPerformanceService PerformanceService { get; set; } = default!;
    [Inject] private IMediaService MediaService { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IVenuesService VenuesService { get; set; } = default!;
    [Inject] private IAppSettingsService AppSettingsService { get; set; } = default!;
    [Inject] private IShowNightClock ShowNight { get; set; } = default!;

    private PaginatedResult<Performance>? _paginatedPerformances;
    private List<Media> _media = [];
    private int _pageSize = AppSettings.DefaultPerformanceHistoryPageSize;
    private int _currentPage = 1;

    // Songs this singer has finished tonight: the same count, from the same night start, as the
    // ✓ in the Singer Queue. The all-time figure is the list's own total, so it always matches
    // the rows the pages hold (a deleted performance leaves both).
    private int _sungTonight;

    private int TotalPages => _paginatedPerformances?.TotalPages ?? 0;

    // DialogHost keys every dialog by request id, so a fresh instance is created per open; this
    // runs exactly once with UserId already bound.
    protected override async Task OnInitializedAsync()
    {
        _pageSize = AppSettingsService.Current.PerformanceHistoryPageSize;
        _currentPage = 1;
        await LoadPageAsync();
    }

    private async Task PreviousPageAsync()
    {
        if (_currentPage > 1)
        {
            _currentPage--;
            await LoadPageAsync();
        }
    }

    private async Task NextPageAsync()
    {
        if (_paginatedPerformances?.HasNextPage ?? false)
        {
            _currentPage++;
            await LoadPageAsync();
        }
    }

    private async Task LoadPageAsync()
    {
        _paginatedPerformances = await PerformanceService.ReadBySingerIdAsync(UserId, pageNumber: _currentPage, pageSize: _pageSize, PerformanceFilter.UnQueued);

        // Re-read with every page load, so a delete or an edit is counted straight away.
        var sungTonight = await PerformanceService.CountSungSinceAsync([UserId], ShowNight.TonightStartedAtUtc());
        _sungTonight = sungTonight.GetValueOrDefault(UserId);

        var mediaIds = _paginatedPerformances.Items.Select(p => p.MediaId).Distinct().ToList();
        var mediaResults = await Task.WhenAll(mediaIds.Select(id => MediaService.ReadAsync(id)));

        _media = mediaResults.Where(m => m is not null).Cast<Media>().ToList();

        StateHasChanged();
    }

    private async Task EnqueueAsync(Media media, Performance sung)
    {
        var enqueued = await PerformanceService.CreateAndEnqueueAsync(new Performance
        {
            SingerId = UserId,
            MediaId = media.Id,
            // The row the host picked, not the newest take: the same song may have two keys.
            Pitch = sung.Pitch,
            Tempo = sung.Tempo,
            LeadVolume = sung.LeadVolume,
            BackingVolume = sung.BackingVolume,
            // Copied: the new row is saved and played on its own, so sharing one dictionary with
            // the old row would let a change to either move the other.
            VoiceVolumes = sung.VoiceVolumes is null ? null : new(sung.VoiceVolumes),
            // Only at the venue it was sung at: another room's look may name a preset or video
            // chosen for that room, so elsewhere the turn takes this venue's playlist.
            Background = sung.VenueId is { } venueId && venueId == VenuesService.SelectedVenueId
                ? VisualisationLooks.BackgroundWithinRanges(sung.Background)
                : null,
        });

        // Stay open when the duplicate warning was declined, so the choice isn't lost.
        if (enqueued is not null)
            await CloseAsync();
    }

    private async Task EditAsync(Media media)
    {
        await DialogService.RequestEditAsync(media, async (media) => await SaveMediaAsync(media));
    }

    /// <summary>Rewrites the record of how it was sung, which is what Add to Queue copies its key,
    /// tempo and levels from. The alias is kept on the record only: a re-queued turn takes the
    /// singer's own name.</summary>
    private async Task EditPerformanceAsync(Performance performance, Media? media)
    {
        await DialogService.RequestEditPerformanceAsync(performance, media, singerName: null, async edit =>
        {
            await edit.SaveAsync(PerformanceService, performance.Id);
            await LoadPageAsync();
        });
    }

    // Always confirmed: history is not recoverable from anywhere else in the app.
    private async Task ConfirmDeleteAsync(Guid performanceId)
    {
        await DialogService.ShowConfirmationAsync("Are you sure you want to delete this <span class=\"kh-emphasis\">performance</span> from the user's history?", async () =>
        {
            await DeleteAsync(performanceId);
        },
        "Delete Performance",
        "Delete");
    }

    private async Task DeleteAsync(Guid performanceId)
    {
        await PerformanceService.DeleteAsync(performanceId);

        await LoadPageAsync();
    }

    private async Task SaveMediaAsync(Media? media)
    {
        if (media is null) return;

        await MediaService.UpdateAsync(media);

        await LoadPageAsync();
    }

    public record DialogRequest : BaseDialogRequest
    {
        public DialogRequest(Guid userId, Action? OnClose) : base(OnClose)
        {
            UserId = userId;
        }

        public Guid UserId { get; init; }
    }
}
