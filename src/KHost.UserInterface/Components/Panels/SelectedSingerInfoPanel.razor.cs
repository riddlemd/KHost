using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.UserInterface.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Components.Panels;

public partial class SelectedSingerInfoPanel : IAsyncDisposable
{
    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private ISingerQueueService SingerQueueService { get; set; } = default!;
    [Inject] private IPerformanceService PerformanceService { get; set; } = default!;
    // The queue as read once per change for this window, shared with the other panels.
    [Inject] private IQueuedPerformances QueuedPerformances { get; set; } = default!;
    [Inject] private IPlaybackService PlaybackService { get; set; } = default!;
    [Inject] private IUsersService UsersService { get; set; } = default!;
    [Inject] private IUserGroupsService UserGroupsService { get; set; } = default!;
    [Inject] private IMediaService MediaService { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IQueuedSongMover SongMover { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ITipsService TipsService { get; set; } = default!;
    [Inject] private IVenuesService VenuesService { get; set; } = default!;
    [Inject] private IShowNightClock ShowNight { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private KHost.Domain.Services.ShortMode.IShortModePlans ShortPlans { get; set; } = default!;
    [Inject] private TimeProvider Clock { get; set; } = default!;
    [Inject] private KHost.Domain.Services.NightLog.ISingerLastSang LastSangReader { get; set; } = default!;

    /// <summary>How often the header's "how long ago" redraws: nothing announces a minute passing.</summary>
    internal static readonly TimeSpan LastSangRedrawEvery = TimeSpan.FromSeconds(30);
    private ITimer? _lastSangClock;

    // The selected singer's last song; known false until read (and after a failed read), so neither a
    // load in progress nor a failure ever shows a regular as "First time".
    private KHost.Domain.Services.NightLog.LastSang? _lastSang;
    private bool _lastSangKnown;
    // The venue's name, only when it was another night: tonight is the room the host is standing in.
    private string? _lastSangVenueName;
    [Inject] private ILogger<SelectedSingerInfoPanel> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();
    private readonly CoalescedRefresh<Stale> _refresh;

    private List<Performance> _performances = [];
    private Dictionary<Guid, Media?> _mediaCache = [];
    private Guid? _selectedPerformanceId;
    private SortableBinding _sortable = default!;
    private int _tonightTotalInCents;
    private int _lifetimeTotalInCents;
    private bool _tippingEnabled = true;

    /// <summary>Whose rows and totals are on screen, so a different singer is read in full.</summary>
    private Guid? _loadedUserId;

    /// <summary>Off for a venue never asked, so an alias stays out of sight until one is wanted.</summary>
    private bool _allowAliases;
    // App Settings → Interface, read at the click so a save applies at once.
    private bool PromptBeforeRemovingPerformance => AppSettings.Current.PromptBeforeRemovingPerformance;

    // The confirm removes the song it was opened for, so the list must not move or open a second
    // one meanwhile: a highlight on another row would name what Remove does not delete.
    private bool _removePending;

    // A second click while the first is still reading or writing is the same press, not a second
    // toggle: both would read the same membership and each change it.
    private bool _togglingRegular;

    // A real double-click's second press lands about 50 ms after the first, by which time the first
    // toggle has usually finished and the flag above is clear: it would flag the singer and then
    // take it back. A press this soon after the last one counted is the same press.
    private static readonly TimeSpan RegularPressWindow = TimeSpan.FromMilliseconds(500);
    private long? _lastRegularPress;

    private int _performanceCount => _performances.Count;

    public SelectedSingerInfoPanel() => _refresh = new CoalescedRefresh<Stale>(RefreshAsync);

    protected override async Task OnInitializedAsync()
    {
        // The row itself drags. Its buttons are filtered out, or a press on play or remove would
        // start a drag instead of doing what it says.
        _sortable = new SortableBinding(
            JS, "songs", ".kh-selected-singer-info-panel__rows", "button", "performanceId", nameof(OnSortEndAsync));

        _subscriptions.Add(Broker.Subscribe<SingerQueueChanged>(_ => Request(Stale.Queue)));
        _subscriptions.Add(Broker.Subscribe<PerformancesChanged>(_ => Request(Stale.Queue)));
        _subscriptions.Add(Broker.Subscribe<MediaLibraryChanged>(_ => Request(Stale.Media)));
        _subscriptions.Add(Broker.Subscribe<VenuesChanged>(_ => Request(Stale.Venue)));
        _subscriptions.Add(Broker.Subscribe<SelectedVenueChanged>(_ => Request(Stale.Venue)));
        _subscriptions.Add(Broker.Subscribe<TipsChanged>(_ => Request(Stale.Tips)));
        // Rows read the playing state off the service as they draw; nothing loaded here goes stale.
        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => InvokeAsync(StateHasChanged)));
        // A short version worked out, or a cut switched, moves a Short turn's length.
        _subscriptions.Add(Broker.Subscribe<KHost.Domain.Services.ShortMode.ShortPlansChanged>(_ => InvokeAsync(StateHasChanged)));
        _lastSangClock = Clock.CreateTimer(_ =>
        {
            if (_lastSang is not null) _ = InvokeAsync(StateHasChanged);
        }, null, LastSangRedrawEvery, LastSangRedrawEvery);

        await _refresh.RequestAsync(Stale.All);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Unlike the singer queue's, this table is absent until the singer has a song, so the
        // hook-up cannot be a first-render one-shot: it has to follow the table in and out.
        await _sortable.SyncAsync(_performances.Count > 0, this);
    }

    [JSInvokable]
    public async Task OnSortEndAsync(string performanceIdStr, int newIndex)
    {
        if (SingerQueueService.SelectedUser is not { } singer) return;
        if (!Guid.TryParse(performanceIdStr, out var performanceId)) return;

        await PerformanceService.MoveToIndexAsync(singer.Id, performanceId, newIndex);
    }

    private Task OnKeyDownAsync(KeyboardEventArgs e)
    {
        if (_removePending || SingerQueueService.SelectedUser is not { } singer) return Task.CompletedTask;

        var currentIdx = _performances.FindIndex(p => p.Id == _selectedPerformanceId);
        var action = ListKeyboardShortcuts.Resolve(
            e.Key, e.ShiftKey, currentIdx, _performances.Count, modified: e.CtrlKey || e.MetaKey || e.AltKey);

        return ListKeyboardShortcuts.DispatchAsync(
            action, currentIdx, canReorder: true,
            select: idx =>
            {
                SelectPerformance(_performances[idx].Id);
                return Task.CompletedTask;
            },
            move: up => up
                ? PerformanceService.MoveUpInQueueAsync(singer.Id, _performances[currentIdx].Id)
                : PerformanceService.MoveDownInQueueAsync(singer.Id, _performances[currentIdx].Id),
            remove: () => RemoveSelectedFromKeyboardAsync(_performances[currentIdx]));
    }

    /// <summary>The row's remove button with its refusal: the loaded song.</summary>
    private Task RemoveSelectedFromKeyboardAsync(Performance performance)
    {
        if (PlaybackService.CurrentPerformance?.Id == performance.Id)
            return Task.CompletedTask;

        return RemoveWithConfirmAsync(performance, selectNeighbour: true);
    }

    private Task LoadAndPlayAsync(Performance performance)
    {
        // An ad is nobody's turn, so it never matches this performance and would trip the guard
        // below for every row on the panel. A host has to be able to take the room back from one.
        if (PlaybackService.State == PlaybackState.Playing
            && !PlaybackService.IsPlayingAd
            && PlaybackService.CurrentPerformance?.Id != performance.Id)
            return Task.CompletedTask;

        if (!_mediaCache.TryGetValue(performance.MediaId, out var media) || media is null)
            return Task.CompletedTask;

        return PlaybackService.LoadAndPlayAsync(DialogService, performance, media, retry: () => LoadAndPlayAsync(performance), Logger);
    }

    private async Task OpenPerformanceHistoryDialogAsync()
    {
        if (SingerQueueService.SelectedUser is null) return;
        await DialogService.ShowSingerPerformanceHistoryAsync(SingerQueueService.SelectedUser.Id);
    }

    private async Task OpenUserEditDialogAsync()
    {
        // Re-read rather than the queue's cached copy: a save replaces group memberships with what
        // the dialog holds, and the dialog edits the object it is handed in place.
        if (SingerQueueService.SelectedUser is not { } selected) return;
        if (await UsersService.ReadAsync(selected.Id) is not { } fresh) return;
        await DialogService.RequestEditAsync(fresh, async user => await SaveUserAsync(user));
    }

    private async Task SaveUserAsync(KHostUser? user)
    {
        if (user is null) return;
        await UsersService.UpdateAsync(user);
        await SingerQueueService.RefreshAsync();
    }

    private async Task OpenAddTipDialogAsync()
    {
        if (SingerQueueService.SelectedUser is not { } user) return;
        await DialogService.RequestEditAsync(null, user.Id, showDate: false, onSave: async savedTip =>
        {
            if (savedTip is null) return;
            await TipsService.CreateAsync(savedTip);
            await _refresh.RequestAsync(Stale.Tips);
        });
    }

    /// <param name="selectNeighbour">Keyboard removal keeps a row selected so the next key press
    /// still has something to act on.</param>
    private Task RemoveWithConfirmAsync(Performance performance, bool selectNeighbour = false)
    {
        if (_removePending) return Task.CompletedTask;

        _removePending = PromptBeforeRemovingPerformance;

        _mediaCache.TryGetValue(performance.MediaId, out var media);
        var song = WebUtility.HtmlEncode(media?.Title ?? "this song");
        var singer = WebUtility.HtmlEncode(SingerQueueService.SelectedUser?.Name ?? "the singer");

        return DialogService.ConfirmIfAsync(
            PromptBeforeRemovingPerformance,
            async () =>
            {
                try
                {
                    // Read at confirm time: the list can refresh while the dialog is open.
                    var index = _performances.FindIndex(p => p.Id == performance.Id);
                    var neighbour = ListKeyboardShortcuts.NeighbourAfterRemoval(index, _performances.Count);
                    Guid? neighbourId = neighbour >= 0 ? _performances[neighbour].Id : null;

                    await PerformanceService.DeleteAsync(performance.Id);

                    if (selectNeighbour && neighbourId is { } id)
                        await InvokeAsync(() => SelectPerformance(id));
                }
                finally
                {
                    _removePending = false;
                }
            },
            $"Remove <span class=\"kh-emphasis\">{song}</span> from <span class=\"kh-emphasis\">{singer}</span>'s queue?",
            "Remove Song",
            "Remove",
            onCancel: () => _removePending = false);
    }

    private async Task OpenMediaEditDialogAsync(Media? media)
    {
        if (media is null) return;
        await DialogService.RequestEditAsync(media, async updated =>
        {
            if (updated is not null)
                await MediaService.UpdateAsync(updated);
        });
    }

    /// <summary>Not for the song on screen, playing or paused: the song controls change that one,
    /// and the menu item is disabled with the reason in its tooltip.</summary>
    private async Task OpenEditPerformanceDialogAsync(Performance performance, Media? media, KHostUser singer)
    {
        if (PlaybackService.CurrentPerformance?.Id == performance.Id) return;

        await DialogService.RequestEditPerformanceAsync(performance, media, singer.Name,
            edit => edit.SaveAsync(PerformanceService, performance.Id));
    }

    private string EditPerformanceTooltip(Performance performance)
        => PlaybackService.CurrentPerformance?.Id == performance.Id
            ? "This song is on screen. Change it with the song controls."
            : "Change the name, key, tempo, levels and background this song will be sung with";

    // --- handing a queued song to another singer, in tonight's queue or not yet ---

    private static string MoveToSingerTooltip(bool isCurrent)
        => isCurrent ? "This song is on screen now."
            : "Give this song to another singer, in tonight's queue or not yet";

    private Task OpenMoveToSingerAsync(Performance performance, Media? media, KHostUser from)
    {
        if (PlaybackService.CurrentPerformance?.Id == performance.Id) return Task.CompletedTask;

        var title = media?.Title is { Length: > 0 } t ? t : "This song";
        return DialogService.RequestMoveToSingerAsync(title, from.Id, to => MoveToSingerAsync(performance, title, to));
    }

    private async Task MoveToSingerAsync(Performance performance, string title, SongMoveTarget to)
    {
        EnqueueResult? result;
        try
        {
            result = await SongMover.MoveToSingerAsync(performance.Id, to);
        }
        catch (KHostException taken)
        {
            // A new name taken between the lookup and the create: the host's to correct.
            Flash.Show(taken.WhatHappened, FlashType.Warning);
            return;
        }

        string NameOf(Guid id) => SingerQueueService.Users.FirstOrDefault(u => u.Id == id)?.Name ?? "Another singer";
        var toName = to.Name;

        switch (result?.Type)
        {
            case EnqueueResultType.Queued:
                Flash.Show($"{title} moved to {toName}'s queue.", FlashType.Success);
                break;
            case EnqueueResultType.AlreadyQueued:
                Flash.Show($"{toName} already has {title} queued.", FlashType.Warning);
                break;
            case EnqueueResultType.QueuedForAnotherSinger:
                var holder = result.Conflict is { } conflict ? NameOf(conflict.SingerId) : "Another singer";
                Flash.Show($"{holder} already has {title} queued, and this venue doesn't allow a song another singer has.", FlashType.Warning);
                break;
            // Declined at the duplicate warning (the host just said no), or nothing left to move.
        }
    }

    private async Task ToggleIsRegularAsync()
    {
        if (_togglingRegular || SingerQueueService.SelectedUser is not { } user) return;

        var now = Clock.GetTimestamp();
        if (_lastRegularPress is { } last && Clock.GetElapsedTime(last, now) < RegularPressWindow) return;

        _lastRegularPress = now;
        _togglingRegular = true;
        try
        {
            var isRegular = await UserGroupsService.IsUserInGroupAsync(user.Id, KHostUserGroup.RegularGroupId);
            if (isRegular)
                await UserGroupsService.RemoveUserFromGroupAsync(user.Id, KHostUserGroup.RegularGroupId);
            else
                await UserGroupsService.AddUserToGroupAsync(user.Id, KHostUserGroup.RegularGroupId);
        }
        finally
        {
            _togglingRegular = false;
        }
    }

    private void SelectPerformance(Guid performanceId)
    {
        _selectedPerformanceId = performanceId;
        StateHasChanged();
    }

    private void Request(Stale parts) => InvokeAsync(() => _refresh.RequestAsync(parts)).LogFailures(Logger);

    /// <summary>Re-reads only what <paramref name="parts"/> names; the coalescer guarantees no
    /// second call overlaps this one.</summary>
    private async Task RefreshAsync(Stale parts)
    {
        if (parts.HasFlag(Stale.Venue))
        {
            var wasTipping = _tippingEnabled;
            await RefreshVenueSettingsAsync();
            if (wasTipping != _tippingEnabled) parts |= Stale.Tips;
        }

        if (SingerQueueService.SelectedUser is not { } user)
        {
            _performances = [];
            _selectedPerformanceId = null;
            _mediaCache = [];
            _loadedUserId = null;
            _tonightTotalInCents = 0;
            _lifetimeTotalInCents = 0;
            _lastSang = null;
            _lastSangKnown = false;
            StateHasChanged();
            return;
        }

        if (_loadedUserId != user.Id)
            parts |= Stale.Queue | Stale.Tips;

        var performances = _performances;
        if (parts.HasFlag(Stale.Queue))
        {
            performances = (await QueuedPerformances.ReadAsync()).Where(p => p.SingerId == user.Id).ToList();
            parts |= Stale.Media;
        }

        if (parts.HasFlag(Stale.Media))
        {
            // Assigned with the rows they describe, so a render in between never pairs a row with no media.
            _mediaCache = performances.Count > 0
                ? await MediaCacheLoader.ReadByIdAsync(MediaService, performances.Select(p => p.MediaId))
                : [];
            _performances = performances;
            if (!_performances.Any(p => p.Id == _selectedPerformanceId))
                _selectedPerformanceId = null;
        }

        if (parts.HasFlag(Stale.Tips))
            await RefreshTipsAsync(user.Id);

        // Their song ending takes the turn out of the queue, so a queue change is when it moves.
        if (parts.HasFlag(Stale.Queue))
            await RefreshLastSangAsync(user.Id);

        _loadedUserId = user.Id;

        StateHasChanged();
    }

    private async Task RefreshLastSangAsync(Guid userId)
    {
        if (_loadedUserId != userId)
        {
            _lastSang = null;
            _lastSangKnown = false;
        }

        try
        {
            var last = await LastSangReader.ReadAsync(userId);
            _lastSangVenueName = last?.VenueId is { } venueId && !ShowNight.IsTonight(last.EndedAtUtc)
                ? (await VenuesService.ReadAsync(venueId))?.Name
                : null;
            _lastSang = last;
            _lastSangKnown = true;
        }
        catch (Exception ex)
        {
            // Only the header's item is lost; the panel carries on.
            Logger.LogWarning(ex, "Could not read when singer {SingerId} last sang", userId);
            _lastSang = null;
            _lastSangKnown = false;
        }
    }

    // Rendering needs this synchronously, and the venue read is async, so cache it and refresh
    // on venue state changes so toggling tipping takes effect without a reload.
    private async Task RefreshVenueSettingsAsync()
    {
        var venue = await VenuesService.ReadSelectedVenueAsync();

        _tippingEnabled = venue?.Settings.TippingEnabled ?? true;
        _allowAliases = venue?.Settings.AllowAliases ?? false;
    }

    private async Task RefreshTipsAsync(Guid userId)
    {
        if (!_tippingEnabled)
        {
            _tonightTotalInCents = 0;
            _lifetimeTotalInCents = 0;
            return;
        }

        var tips = await TipsService.GetByUserIdAsync(userId);
        _lifetimeTotalInCents = tips.Sum(t => t.AmountInCents);
        // The show night, not the calendar day: a show running past midnight keeps its earlier tips.
        _tonightTotalInCents = tips.Where(t => ShowNight.IsTonight(t.CreatedDate)).Sum(t => t.AmountInCents);
    }

    /// <summary>Whether this turn was queued under a name other than the singer's own.</summary>
    /// <remarks>Compares names, not SungAs presence: that field is filled by default on every row.</remarks>
    private static bool SungUnderAnotherName(Performance performance, KHostUser singer)
    {
        var recorded = performance.SungAs?.Trim();

        return !string.IsNullOrEmpty(recorded)
            && !string.Equals(recorded, singer.Name?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        _subscriptions.Dispose();
        _lastSangClock?.Dispose();
        await _sortable.DisposeAsync();
    }

    [Flags]
    private enum Stale
    {
        None = 0,
        Venue = 1,
        Queue = 2,
        Media = 4,
        Tips = 8,
        All = Venue | Queue | Media | Tips,
    }

    /// <summary>How long a turn marked Short plays; null for one that plays in full (Beta: short mode).</summary>
    private TimeSpan? ShortPlays(Performance performance)
        => ShortPlans.TimelineFor(performance)?.Duration;
}
