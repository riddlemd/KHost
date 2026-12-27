using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Common.Monetary;
using KHost.Domain.Services;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Components.Panels;

public partial class SingerQueuePanel : IAsyncDisposable
{
    [Inject] private ISingerQueueService SingerQueueService { get; set; } = default!;
    [Inject] private IPerformanceService PerformanceService { get; set; } = default!;
    // The queue as read once per change for this window, shared with the other panels.
    [Inject] private IQueuedPerformances QueuedPerformances { get; set; } = default!;
    [Inject] private IShowNightClock ShowNight { get; set; } = default!;
    [Inject] private IMediaService MediaService { get; set; } = default!;
    [Inject] private IPlaybackService PlaybackService { get; set; } = default!;
    [Inject] private IUsersService UsersService { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IVenuesService VenuesService { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ILogger<SingerQueuePanel> Logger { get; set; } = default!;
    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private ITipMoves TipMoves { get; set; } = default!;
    [Inject] private IPinnedSingers Pins { get; set; } = default!;
    [Inject] private IIdleSingerCountdown IdleCountdown { get; set; } = default!;
    [Inject] private TimeProvider Time { get; set; } = default!;

    /// <summary>How often the hourglasses redraw: nothing announces a minute passing, and removal
    /// itself lands within the remover's own 10 s check.</summary>
    internal static readonly TimeSpan CountdownRedrawEvery = TimeSpan.FromSeconds(10);
    private ITimer? _countdownClock;
    [Inject] private ISingerSkips Skips { get; set; } = default!;

    private const string UnpinnedTitle = "Pin: keep in the queue if they run out of songs";
    private const string PinnedTitle = "Pinned: stays in the queue with no songs · click to unpin";
    [Inject] private KHost.Domain.Services.ShortMode.IShortModePlans ShortPlans { get; set; } = default!;

    /// <summary>Fired when the add-singer target is queued, not a click on an existing singer.</summary>
    [Parameter] public EventCallback OnSingerAdded { get; set; }

    private readonly SubscriptionSet _subscriptions = new();
    private readonly CoalescedRefresh<Stale> _refresh;

    private const int SingerSuggestionLimit = 20;

    /// <summary>The selected row's class: the row draws with it and the scroll finds the row by it.</summary>
    private const string SelectedRowClass = "kh-singer-queue-panel__singer-queue__singer--selected";

    /// <summary>Where singers go when no performance of theirs carries a venue at all.</summary>
    private const string NoVenueGroup = "Not sung here before";

    /// <summary>A deleted venue still names a group; it just cannot name itself.</summary>
    private const string UnknownVenueGroup = "Another venue";

    private KHostUser? _pickedSinger;
    private string _newSingerName = string.Empty;
    private Dictionary<Guid, TimeSpan> _nextSongLengths = [];
    private Dictionary<Guid, int> _performanceCounts = [];
    private IReadOnlyDictionary<Guid, int> _sungTonight = new Dictionary<Guid, int>();
    private Dictionary<Guid, RecentVenueVisit> _lastVenues = [];
    private Dictionary<Guid, string> _venueNames = [];

    /// <summary>Whether the venue in effect removes idle singers: the pin button shows only then.</summary>
    private bool _offerPins;
    private bool _showIdleCountdown = true;
    private bool _showEwt = true;

    // The selected venue's (or tonight's host's) rounding, read with the venue's other settings.
    private EstimatedWaitRounding _ewtRounding;

    // ...and its changeover, as the nearest choice Edit Venue offers.
    private int _ewtGapSeconds;
    // App Settings → Interface, read at the click so a save applies at once.
    private bool PromptBeforeRemovingSinger => AppSettings.Current.PromptBeforeRemovingSinger;
    private Guid? _lastScrolledSingerId;
    private SortableBinding _sortable = default!;

    // The confirm removes the singer it was opened for, so the list must not move or open a second
    // one meanwhile: a highlight on another row would name what Remove does not delete.
    private bool _removePending;

    public SingerQueuePanel() => _refresh = new CoalescedRefresh<Stale>(RefreshAsync);

    protected override void OnInitialized()
    {
        // The row itself drags. Its buttons are filtered out so a press on remove or an arrow
        // does what it says, and the locked row still refuses to move.
        _sortable = new SortableBinding(
            JS, "singers", ".kh-singer-queue-panel__singer-queue",
            "button, .kh-singer-queue-panel__singer-queue__singer--locked", "singerId", nameof(OnSortEndAsync));

        _subscriptions.Add(Broker.Subscribe<SingerQueueChanged>(_ => Request(Stale.Queue)));
        _subscriptions.Add(Broker.Subscribe<PerformancesChanged>(_ => Request(Stale.Queue)));
        // A Short turn's wait moves when its short version is worked out or a cut is switched.
        _subscriptions.Add(Broker.Subscribe<KHost.Domain.Services.ShortMode.ShortPlansChanged>(_ => Request(Stale.Queue)));
        _subscriptions.Add(Broker.Subscribe<VenuesChanged>(_ => Request(Stale.Venue)));
        _subscriptions.Add(Broker.Subscribe<SelectedVenueChanged>(_ => Request(Stale.Venue)));
        // Rows read who is singing off the service as they draw; nothing loaded here goes stale.
        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => InvokeAsync(StateHasChanged)));
        _subscriptions.Add(Broker.Subscribe<TipMovesChanged>(_ => InvokeAsync(StateHasChanged)));
        _subscriptions.Add(Broker.Subscribe<SingerPinsChanged>(_ => InvokeAsync(StateHasChanged)));
        _subscriptions.Add(Broker.Subscribe<IdleCountdownsChanged>(_ => InvokeAsync(StateHasChanged)));
        _countdownClock = Time.CreateTimer(_ =>
        {
            if (_offerPins && _showIdleCountdown) _ = InvokeAsync(StateHasChanged);
        }, null, CountdownRedrawEvery, CountdownRedrawEvery);
        _subscriptions.Add(Broker.Subscribe<SingerSkipsChanged>(_ => InvokeAsync(StateHasChanged)));
    }

    protected override Task OnParametersSetAsync() => _refresh.RequestAsync(Stale.All);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await _sortable.SyncAsync(true, this);

        // Only on an actual selection change: scrolling on every render yanks the list while
        // the host is scrolling it by hand.
        if (SingerQueueService.SelectedUserId is { } selectedId && selectedId != _lastScrolledSingerId)
        {
            _lastScrolledSingerId = selectedId;
            await ScrollToSelectedSingerAsync();
        }
    }

    [JSInvokable]
    public async Task OnSortEndAsync(string userIdStr, int newIndex)
    {
        if (Guid.TryParse(userIdStr, out var userId))
            await SingerQueueService.MoveUserToIndexAsync(userId, newIndex);
    }

    private async Task<IReadOnlyList<KHostUser>> SearchSingersAsync(string query)
    {
        var result = await UsersService.SearchAsync(
            query, 1, SingerSuggestionLimit, sort: null, new UserSearchOptions { SingersOnly = true });

        if (result.Items.Count == 0)
            return result.Items;

        _lastVenues = new Dictionary<Guid, RecentVenueVisit>(
            await PerformanceService.ReadLastVenueBySingersAsync(result.Items.Select(u => u.Id)));

        return RankByVenue(result.Items, _lastVenues, VenuesService.SelectedVenueId);
    }

    /// <summary>Orders by venue: current first, recent next, no-venue last; recency within each.</summary>
    public static IReadOnlyList<KHostUser> RankByVenue(
        IReadOnlyList<KHostUser> singers,
        IReadOnlyDictionary<Guid, RecentVenueVisit> lastVenues,
        Guid? currentVenueId)
    {
        Guid? VenueOf(KHostUser singer)
            => lastVenues.TryGetValue(singer.Id, out var visit) ? visit.VenueId : null;

        DateTime LastSungOn(KHostUser singer)
            => lastVenues.TryGetValue(singer.Id, out var visit) ? visit.LastSungOn : DateTime.MinValue;

        return
        [
            .. singers
                .GroupBy(VenueOf)
                .OrderByDescending(group => group.Key is not null && group.Key == currentVenueId)
                .ThenByDescending(group => group.Key is not null)
                .ThenByDescending(group => group.Max(LastSungOn))
                .SelectMany(group => group.OrderByDescending(LastSungOn).ThenBy(singer => singer.Name))
        ];
    }

    /// <summary>Reads the ephemeral flag, not the provider: the mark says tonight, not a plugin.</summary>
    private static bool JoinedFromTheRoom(KHostUser singer)
        => singer.ForeignKeys.Any(key => key.IsEphemeral);

    private string? GroupForSinger(KHostUser singer)
        => _lastVenues.TryGetValue(singer.Id, out var visit)
            ? _venueNames.GetValueOrDefault(visit.VenueId, UnknownVenueGroup)
            : NoVenueGroup;

    private async Task OnSingerPickedAsync(KHostUser? singer)
    {
        _pickedSinger = singer;

        // Choosing a known singer is the whole action. There is nothing left for the button to do,
        // and the text is already theirs because the box sets it before it reports the choice.
        if (singer is not null)
            await AddUserAsync();
    }

    private async Task AddUserAsync()
    {
        if (string.IsNullOrWhiteSpace(_newSingerName)) return;

        var name = _newSingerName.Trim();

        // A singer picked from the list is already the one meant; a name that matches nobody is a
        // new singer. Typing after picking clears the pick, so the two cannot disagree. The lookup
        // folds case and accents as the unique index does, so "Jose" finds "José" rather than
        // trying to create a second one.
        KHostUser user;
        try
        {
            user = _pickedSinger
                ?? await UsersService.FindByNameAsync(name)
                ?? await UsersService.CreateAsync(new KHostUser { Name = name });
        }
        catch (KHostException taken)
        {
            // A name taken between the lookup and the create is the host's to correct, not a
            // reason for the error boundary to rebuild the dashboard.
            Flash.Show(taken.WhatHappened, FlashType.Warning);
            return;
        }

        await SingerQueueService.AddAndSelectUserAsync(user.Id);

        _pickedSinger = null;
        _newSingerName = string.Empty;

        await OnSingerAdded.InvokeAsync();
    }

    private async Task OnKeyDownAsync(KeyboardEventArgs e)
    {
        if (_removePending) return;

        var users = SingerQueueService.Users;
        var currentIdx = users.ToList().FindIndex(u => u.Id == SingerQueueService.SelectedUserId);
        var action = ListKeyboardShortcuts.Resolve(
            e.Key, e.ShiftKey, currentIdx, users.Count, modified: e.CtrlKey || e.MetaKey || e.AltKey);

        await ListKeyboardShortcuts.DispatchAsync(
            action, currentIdx, canReorder: true,
            select: idx => SingerQueueService.SelectUserAsync(users[idx].Id),
            move: up => up
                ? SingerQueueService.MoveUserUpAsync(users[currentIdx].Id)
                : SingerQueueService.MoveUserDownAsync(users[currentIdx].Id),
            remove: () => RemoveSelectedFromKeyboardAsync(users[currentIdx]));
    }

    /// <summary>The row's remove button with its refusal: the singer at the mic.</summary>
    private Task RemoveSelectedFromKeyboardAsync(KHostUser user)
    {
        if (PlaybackService.CurrentlyPerformingUserId == user.Id)
            return Task.CompletedTask;

        return ConfirmRemoveUserAsync(user, selectNeighbour: true);
    }

    /// <summary>Each singer's estimated wait, in queue order: the length of the next song of
    /// everyone above them, plus the venue's changeover for each of those who has one.
    /// One pass per render, not one per row.</summary>
    private TimeSpan[] EstimatedWaits(IReadOnlyList<KHostUser> users)
    {
        var waits = new TimeSpan[users.Count];
        var total = TimeSpan.Zero;
        var changeover = TimeSpan.FromSeconds(_ewtGapSeconds);

        for (var i = 0; i < users.Count; i++)
        {
            waits[i] = total;

            // A singer with nothing queued is passed over, so there is no changeover to count.
            if (_nextSongLengths.TryGetValue(users[i].Id, out var length))
                total += length + changeover;
        }

        return waits;
    }

    private async Task ScrollToSelectedSingerAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("scrollIntoViewSmooth", $".{SelectedRowClass}");
        }
        catch { }
    }

    /// <param name="selectNeighbour">Keyboard removal keeps a row selected so the next key press
    /// still has something to act on; the queue clears the selection of a removed singer.</param>
    private Task ConfirmRemoveUserAsync(KHostUser user, bool selectNeighbour = false)
    {
        if (_removePending) return Task.CompletedTask;

        _removePending = PromptBeforeRemovingSinger;

        return DialogService.ConfirmIfAsync(
            PromptBeforeRemovingSinger,
            async () =>
            {
                try
                {
                    // Read at confirm time: the queue can move while the dialog is open.
                    var users = SingerQueueService.Users;
                    var index = users.ToList().FindIndex(u => u.Id == user.Id);
                    var neighbour = ListKeyboardShortcuts.NeighbourAfterRemoval(index, users.Count);
                    Guid? neighbourId = neighbour >= 0 ? users[neighbour].Id : null;

                    await SingerQueueService.RemoveUserAsync(user.Id);

                    if (selectNeighbour && neighbourId is { } id)
                        await SingerQueueService.SelectUserAsync(id);
                }
                finally
                {
                    _removePending = false;
                }
            },
            // The message is markup, and a singer's name is whatever was typed into the add box.
            $"Are you sure you want to remove <span class=\"kh-emphasis\">{WebUtility.HtmlEncode(user.Name)}</span> from the queue?",
            "Remove Singer From Queue",
            "Remove",
            onCancel: () => _removePending = false);
    }

    private static string QueuedText(int count) => $"{count} {(count == 1 ? "song" : "songs")} queued";

    private void Request(Stale parts) => InvokeAsync(() => _refresh.RequestAsync(parts)).LogFailures(Logger);

    private async Task RefreshAsync(Stale parts)
    {
        if (parts.HasFlag(Stale.Queue))
            await RefreshPerformanceCountsAsync();
        if (parts.HasFlag(Stale.Venue))
            await RefreshVenueSettingsAsync();

        StateHasChanged();
    }

    // Rendering needs this synchronously, and the venue read is async, so cache it and refresh
    // on venue state changes so saving the setting takes effect without a reload. The names are
    // read here too: a venue renamed from the menu's flyout must head its singers' group at once.
    private async Task RefreshVenueSettingsAsync()
    {
        var venue = await VenuesService.ReadSelectedVenueAsync();

        _showEwt = venue?.Settings.ShowEstimatedWaitTime ?? true;
        _ewtRounding = venue?.Settings.EstimatedWaitRounding ?? EstimatedWaitRounding.Off;
        _ewtGapSeconds = EstimatedWaitGap.NearestChoice(venue?.Settings.EstimatedWaitGapSeconds ?? 0);

        // A pin only keeps a singer from idle removal, so with removal off there is nothing to pin.
        _offerPins = venue?.Settings.RemoveIdleSingersAfterMinutes > 0;
        _showIdleCountdown = venue?.Settings.ShowIdleSingerCountdown ?? true;

        var venues = await VenuesService.ReadAllAsync(pageSize: 0);
        _venueNames = venues.Items.ToDictionary(v => v.Id, v => v.Name);
    }

    /// <summary>The coin's hover text: the row shows no amount, so the details live here.</summary>
    private static string TipMoveText(TipMove move)
        => $"Moved up {move.Places} place{(move.Places == 1 ? "" : "s")} · "
         + $"{move.AmountInCents.CentsToCurrencyString()} tip at {move.TipAt.ToLocalTime():t} · click to clear";

    private string GetSingerRowClasses(Guid userId, bool isFirst)
    {
        var classes = new List<string> { "kh-singer-queue-panel__singer-queue__singer" };

        if (SingerQueueService.SelectedUserId == userId)
            classes.Add(SelectedRowClass);

        if (isFirst && SingerQueueService.IsTopSlotLocked)
            classes.Add("kh-singer-queue-panel__singer-queue__singer--locked");

        return string.Join(" ", classes);
    }

    private async Task RefreshPerformanceCountsAsync()
    {
        var queued = await QueuedPerformances.ReadAsync();
        var bySinger = queued.GroupBy(p => p.SingerId).ToDictionary(g => g.Key, g => g.ToList());

        _performanceCounts.Clear();
        foreach (var user in SingerQueueService.Users)
            _performanceCounts[user.Id] = bySinger.GetValueOrDefault(user.Id)?.Count ?? 0;

        // Each queued singer's next turn: the first of theirs in queue order.
        var nextTurns = SingerQueueService.Users
            .Select(u => bySinger.GetValueOrDefault(u.Id)?[0])
            .OfType<Performance>()
            .ToList();

        // Songs sung tonight, from the show night's start (the venue's Night ends at), in one query.
        _sungTonight = await PerformanceService.CountSungSinceAsync(
            SingerQueueService.Users.Select(u => u.Id), ShowNight.TonightStartedAtUtc());

        var media = await MediaCacheLoader.ReadByIdAsync(MediaService, nextTurns.Select(p => p.MediaId));

        _nextSongLengths = nextTurns
            .Where(p => media.GetValueOrDefault(p.MediaId)?.Duration is not null)
            .ToDictionary(p => p.SingerId, p => ShortPlans.TimelineFor(p) is { } timeline
                // A turn marked Short holds the room for its short length (Beta: short mode).
                ? timeline.Duration
                : media[p.MediaId]!.Duration!.Value);
    }

    public async ValueTask DisposeAsync()
    {
        _subscriptions.Dispose();
        _countdownClock?.Dispose();
        await _sortable.DisposeAsync();
    }

    [Flags]
    private enum Stale
    {
        None = 0,
        Venue = 1,
        Queue = 2,
        All = Venue | Queue,
    }
}
