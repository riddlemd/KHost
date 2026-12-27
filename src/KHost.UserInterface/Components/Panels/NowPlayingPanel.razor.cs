using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Common.Lyrics;
using KHost.Common.Media;
using KHost.UserInterface.Services;
using KHost.UserInterface.Models;
using KHost.Domain.Services;
using KHost.Domain.Services.NightLog;

namespace KHost.UserInterface.Components.Panels;

public partial class NowPlayingPanel : IAsyncDisposable
{
    [Inject] private IPlaybackService PlaybackService { get; set; } = default!;
    [Inject] private KHost.Domain.Services.Playback.ICurrentAd CurrentAd { get; set; } = default!;
    [Inject] private ISingerQueueService SingerQueueService { get; set; } = default!;
    [Inject] private IPerformanceService PerformanceService { get; set; } = default!;
    [Inject] private IMediaService MediaService { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<NowPlayingPanel> Logger { get; set; } = default!;
    [Inject] private INextSingerCardService NextSingerCard { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ITimedLyricsService LyricsService { get; set; } = default!;
    [Inject] private TimeProvider Clock { get; set; } = default!;
    [Inject] private IVenuesService VenuesService { get; set; } = default!;
    [Inject] private ISingerSkips SingerSkips { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private KHost.Domain.Services.ShortMode.IShortModePlans ShortPlans { get; set; } = default!;
    [Inject] private KHost.Domain.Services.ShortMode.IShortPlayback ShortPlayback { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();
    private readonly CoalescedRefresh<Stale> _playNextRefresh;

    /// <summary>Whether there is anybody to name. Read off the queue rather than asked of the
    /// card service on every render, which would reach the database to paint a button.</summary>
    private bool _canAnnounce => SingerQueueService.Users.Count > 0;

    private bool _isAnnounced => NextSingerCard.IsAnnounced;

    private string AnnounceTitle => _isAnnounced
        ? "Take who is up off the screens (Ctrl+Shift+Enter)"
        : _canAnnounce
            ? "Put who is up on the screens (Ctrl+Shift+Enter)"
            : "Nobody is queued to announce (Ctrl+Shift+Enter)";

    /// <summary>The ad's Stop works only once the ad plays: StopAsync passes over one still starting.</summary>
    private string AdStopTitle => PlaybackService.State switch
    {
        PlaybackState.Stopping => "Fading out…",
        PlaybackState.Stopped => "The ad is starting",
        _ => "Stop the ad (Ctrl+Backspace)",
    };

    /// <summary>How long Pause/Play, Stop and the progress bar ignore clicks after a song starts. A
    /// double click on Play next or a queue ▶ otherwise lands its second click on whatever the panel
    /// draws there once the song loads. The buttons keep their usual look; the shortcuts click the
    /// same buttons, so a doubled key press is held off too.</summary>
    internal static readonly TimeSpan StartLock = TimeSpan.FromSeconds(2);

    // The song the lock is watching, whether it has played yet, and when the lock last (re)started:
    // at the load, then again at its first play, so a slow load doesn't eat the two seconds.
    private Guid? _startPerformanceId;
    private bool _startPlayed;
    private DateTimeOffset? _startedAt;

    private ElementReference _trackRef;
    private IJSObjectReference? _seekBar;

    // Read once per song and kept: the playhead redraws twice a second, and asking the provider
    // on each of those would reopen the song's container every time.
    private Guid? _lanesMediaId;
    private bool _hasTimedLyrics;
    private IReadOnlyList<LyricLane> _lanes = [];
    private LyricLane? _oneLane;

    // The rotation's own head, never the console's selection: Ctrl/Cmd+Enter and the button beside
    // Announce both mean "whoever is up next", regardless of who a host has clicked on.
    private KHostUser? _topSinger;
    private Performance? _playNextPerformance;
    private Media? _playNextMedia;

    // Set from the press until the start is done. Fading the bed out takes a second or two, and a
    // button still looking live meanwhile invites the second press.
    private bool _startingNext;

    private bool _canPlayNext => _playNextMedia?.Status == MediaStatus.Ready && !_startingNext;

    private string PlayNextLabel => _topSinger is { } singer ? $"Play {singer.Name}'s song" : "Play next";

    private string PlayNextTitle => (_topSinger is null
            ? "Nobody is queued to play"
            : _playNextMedia is null
                ? $"{_topSinger.Name} has no songs queued"
                : _playNextMedia.Status == MediaStatus.Broken
                    ? "This song is marked broken and can't be played"
                    : _playNextMedia.Status.IsAcquiring()
                        ? "This song is still downloading"
                        : _playNextMedia.Status != MediaStatus.Ready
                            ? "This song isn't ready to play"
                            : $"Play {_topSinger.Name}'s next song")
        + " (Ctrl+Enter)";

    // The step the singer up next would take on Skip (the venue's steps and their skip count), read
    // with the queue so the button's hover can say it.
    private SkipStep? _nextSkipStep;
    private bool _skipping;
    private long? _lastSkipPress;

    // A second click this soon after a skip is the same press: it would skip whoever just came up.
    private static readonly TimeSpan SkipPressWindow = TimeSpan.FromMilliseconds(500);

    private bool _canSkip => SingerQueueService.Users.Count > 1 && !_skipping && !_startingNext;

    private string SkipTitle => SingerQueueService.Users.FirstOrDefault() is not { } singer
        ? "Nobody is queued to skip"
        : SingerQueueService.Users.Count < 2
            ? $"Nobody is behind {singer.Name} to skip past"
            : $"Skip {singer.Name} ({NightLogText.Ordinal(SingerSkips.CountFor(singer.Id) + 1)} skip): "
              + (_nextSkipStep is { } step ? SkipText.Of(step).ToLowerInvariant() : "move them down");

    public NowPlayingPanel() => _playNextRefresh = new CoalescedRefresh<Stale>(_ => RefreshPlayNextAsync());

    protected override void OnInitialized()
    {
        // Whatever is up when the panel is built has already started: opening or reloading the
        // console mid-song locks nothing.
        _startPerformanceId = PlaybackService.CurrentPerformance?.Id;
        _startPlayed = true;

        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(changed =>
        {
            TrackStart();
            InvokeAsync(RefreshLanesAsync).LogFailures(Logger);
            OnStateChanged(null, EventArgs.Empty);
        }));

        // A short version's length and marks move when it is set or a cut is switched; its lanes too.
        _subscriptions.Add(Broker.Subscribe<KHost.Domain.Services.ShortMode.ShortPlaybackChanged>(_ =>
            InvokeAsync(() => RefreshLanesAsync(reread: true)).LogFailures(Logger)));

        // The lanes take the words' own colors, which the adjustments can move mid-song.
        _subscriptions.Add(Broker.Subscribe<TimedLyricsSettingsChanged>(_ => InvokeAsync(() => RefreshLanesAsync(reread: true)).LogFailures(Logger)));

        // Any of these can change who is up next or what their top song looks like.
        _subscriptions.Add(Broker.Subscribe<SingerQueueChanged>(_ => RequestPlayNext()));
        _subscriptions.Add(Broker.Subscribe<PerformancesChanged>(_ => RequestPlayNext()));
        _subscriptions.Add(Broker.Subscribe<MediaLibraryChanged>(_ => RequestPlayNext()));
        // Skip's step is the venue's and the singer's count; who is next is not.
        _subscriptions.Add(VenueChanges.Subscribe(_ => RequestPlayNext()));
        _subscriptions.Add(Broker.Subscribe<SingerSkipsChanged>(_ => RequestPlayNext()));

        // The card can come down without this panel's button: another circuit, or the screen
        // drawing over it.
        _subscriptions.Add(Broker.Subscribe<NextSingerAnnounced>(_ => OnStateChanged(null, EventArgs.Empty)));
        _subscriptions.Add(Broker.Subscribe<NextSingerWithdrawn>(_ => OnStateChanged(null, EventArgs.Empty)));

        // The only panel that takes the position clock: it draws the playhead, and a redraw is all
        // it does with either event.
        PlaybackService.PositionChanged += OnStateChanged;

        InvokeAsync(RefreshLanesAsync).LogFailures(Logger);
        RequestPlayNext();
    }

    /// <summary>Same load-then-play path the queue's own ▶ button uses
    /// (<see cref="PlaybackStarts.LoadAndPlayAsync"/>): do nothing while a song is loaded.</summary>
    private async Task PlayNextAsync()
    {
        if (_startingNext || PlaybackService.CurrentPerformance is not null) return;
        if (_playNextPerformance is not { } performance || _playNextMedia is not { } media) return;

        _startingNext = true;
        StateHasChanged();

        try
        {
            await PlaybackService.LoadAndPlayAsync(DialogService, performance, media, retry: PlayNextAsync, Logger);
        }
        finally
        {
            _startingNext = false;
            StateHasChanged();
        }
    }

    private void RequestPlayNext() => InvokeAsync(() => _playNextRefresh.RequestAsync(Stale.PlayNext)).LogFailures(Logger);

    private async Task RefreshPlayNextAsync()
    {
        _topSinger = SingerQueueService.Users.FirstOrDefault();
        _nextSkipStep = _topSinger is null ? null : await SingerSkips.NextStepForAsync(_topSinger.Id);
        _playNextPerformance = _topSinger is null ? null : await PerformanceService.ReadSingersNextPerformanceAsync(_topSinger.Id);
        _playNextMedia = _playNextPerformance is null ? null : await MediaService.ReadAsync(_playNextPerformance.MediaId);

        StateHasChanged();
    }

    /// <summary>Notes a new song arriving and its first play; a resume after a pause is neither.</summary>
    private void TrackStart()
    {
        var performance = PlaybackService.CurrentPerformance?.Id;
        if (performance != _startPerformanceId)
        {
            _startPerformanceId = performance;
            _startPlayed = false;
            _startedAt = performance is null ? null : Clock.GetUtcNow();
        }

        if (performance is not null && !_startPlayed && PlaybackService.State == PlaybackState.Playing)
        {
            _startPlayed = true;
            _startedAt = Clock.GetUtcNow();
        }
    }

    private bool JustStarted()
    {
        TrackStart();
        return _startedAt is { } at && Clock.GetUtcNow() - at < StartLock;
    }

    private Task PauseAsync() => JustStarted() ? Task.CompletedTask : PlaybackService.PauseAsync();

    private Task StopAsync() => JustStarted() ? Task.CompletedTask : PlaybackService.StopAsync();

    /// <summary>The ad line, also its hover: a long name is cut to three lines beside the buttons.</summary>
    // From the ad, not CurrentMedia: a voiceover-only ad loads nothing on the main channel.
    private string AdLine => string.IsNullOrWhiteSpace(CurrentAd.Title) ? "Ad playing" : $"Ad playing: {CurrentAd.Title}";

    /// <summary>The ordinary stop: the venue's Stop fade, then what follows a finished ad. The
    /// start lock is a song's (a double click on Play next landing on Stop); an ad has none.</summary>
    private Task StopAdAsync() => PlaybackService.StopAsync();

    /// <summary>Back to the start of the song and playing, from a pause or a stop's fade too (a play
    /// during the fade cancels the stop). Held by the start lock like Pause and Stop.</summary>
    private async Task RestartAsync()
    {
        if (PlaybackService.CurrentMedia is null || JustStarted()) return;

        if (!await PlaybackService.HasConnectedScreenAsync())
        {
            await DialogService.ShowNoScreensAsync();
            return;
        }

        await PlaybackService.SeekAsync(TimeSpan.Zero);
        await PlaybackService.PlayAsync();
    }

    private async Task PlayAsync()
    {
        if (JustStarted()) return;

        if (!await PlaybackService.HasConnectedScreenAsync())
        {
            await DialogService.ShowNoScreensAsync();
            return;
        }

        await PlaybackService.PlayAsync();
    }

    /// <summary>Skips the singer up next by the venue's step for their skip count
    /// (<see cref="ISingerSkips"/>), and says what it did and who is up now. A card naming them comes
    /// down: they are no longer next.</summary>
    private async Task SkipNextSingerAsync()
    {
        var now = Clock.GetTimestamp();
        if (_skipping || (_lastSkipPress is { } last && Clock.GetElapsedTime(last, now) < SkipPressWindow)) return;
        // Whoever is behind them comes up, whatever the step: read before the queue moves.
        if (SingerQueueService.Users is not [_, var next, ..]) return;

        _lastSkipPress = now;
        _skipping = true;
        try
        {
            if (await SingerSkips.SkipTopSingerAsync() is not { } outcome) return;

            // A card that is up follows the queue to whoever is next now; nothing to do for it here.
            Flash.Show($"{outcome.Singer.Name} {SkipText.Did(outcome)} ({NightLogText.Ordinal(outcome.SkipNumber)} skip). {next.Name} is up next.",
                FlashType.Success);
        }
        finally
        {
            _skipping = false;
        }
    }

    /// <summary>Puts who is up on the screens, or takes them off while the card is up.</summary>
    private async Task ToggleNextSingerAsync()
    {
        if (NextSingerCard.IsAnnounced)
        {
            await NextSingerCard.WithdrawAsync();
            return;
        }

        if (!await NextSingerCard.AnnounceAsync())
            Flash.Show("Nobody is queued to announce.", FlashType.Warning);
    }

    private async Task SeekToClickAsync(MouseEventArgs e)
    {
        // The start lock holds the bar too; a short version seeks within the length it plays.
        if (PlaybackService.CurrentMedia is not { } media || PlayedDuration(media) is not { } duration || JustStarted())
            return;

        _seekBar ??= await JS.InvokeAsync<IJSObjectReference>("import", "/js/seek-bar.js");

        var fraction = await _seekBar.InvokeAsync<double>("fractionFromClick", _trackRef, e.ClientX);

        await PlaybackService.SeekAsync(duration * fraction);
    }

    /// <summary>Works out who sings where when the song changes, or when its words are adjusted.</summary>
    private Task RefreshLanesAsync() => RefreshLanesAsync(reread: false);

    private async Task RefreshLanesAsync(bool reread)
    {
        var media = PlaybackService.CurrentMedia;
        var sameSong = media?.Id == _lanesMediaId;
        if (sameSong && !reread) return;

        // A re-read keeps the old lanes up until the new ones are in, rather than blinking them out.
        if (!sameSong)
        {
            _lanesMediaId = media?.Id;
            _lanes = [];
            _oneLane = null;
            _hasTimedLyrics = false;
        }

        if (media is null) return;

        TimedLyrics? lyrics;
        try { lyrics = await LyricsService.GetTimedLyricsAsync(media.FilePath); }
        // Nothing awaits this; a failure only costs the lanes, and the plain bar still seeks.
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
                Logger.LogWarning(ex, "The lyric lanes for {FilePath} could not be read", media.FilePath);
            return;
        }

        // A newer song may have started while this one was being read.
        if (_lanesMediaId != media.Id) return;

        // The offset moves only words KHost draws; a CD+G or a video carries its own in the picture.
        _hasTimedLyrics = lyrics is not null;

        if (lyrics is null)
        {
            StateHasChanged();
            return;
        }

        // A short version's words, on the short clock the bar runs to.
        if (ShortPlayback.TimelineFor(media.Id) is { } timeline) lyrics = timeline.Remap(lyrics);

        _lanes = LyricLanes.SungSpansByVoice(lyrics);
        _oneLane = LyricLanes.SungSpansAsOneLane(lyrics);
        StateHasChanged();
    }

    private void OnStateChanged(object? sender, EventArgs e) => InvokeAsync(StateHasChanged);

    // --- the short version (Beta: short mode) ---

    private bool IsShort(Media media) => ShortPlayback.TimelineFor(media.Id) is not null;

    /// <summary>How long the song plays: its short version's length when it has one.</summary>
    private TimeSpan? PlayedDuration(Media media) => ShortPlayback.PlayedDuration(media);

    /// <summary>A jump on the bar. Ahead: solid, click to keep that part. Kept: dotted, click to cut
    /// it again. Passed: faint, nothing left to change.</summary>
    private sealed record CutMark(int Index, double Percent, string Kind, string Title, bool On);

    private IEnumerable<CutMark> CutMarks(Media media, double lengthSeconds)
    {
        if (ShortPlayback.TimelineFor(media.Id) is not { } timeline || ShortPlans.Read(media.Id) is not { } plan || lengthSeconds <= 0)
            yield break;

        var songNow = timeline.ToSong(PlaybackService.Position.TotalSeconds);

        for (var i = 0; i < plan.Cuts.Count; i++)
        {
            var cut = plan.Cuts[i];
            var at = timeline.ToShort(cut.From);
            var span = $"{ShortVersionDisplay.Time(cut.From)} → {ShortVersionDisplay.Time(cut.To)}";

            var (kind, title) = songNow >= cut.From
                ? ("passed", cut.On ? $"Jumped {span}" : $"Played {span} in full")
                : cut.On
                    ? ("ahead", $"Jumps {span}, saving {ShortVersionDisplay.Time(cut.Saves)}. Click to keep this part.")
                    : ("kept", $"Keeps {span}. Click to cut it again.");

            yield return new CutMark(i, Math.Clamp(at / lengthSeconds * 100, 0, 100), kind, title, cut.On);
        }
    }

    private async Task ToggleCutAsync(Media media, CutMark mark)
    {
        // The marks sit on the bar, so the bar's start lock holds them too.
        if (mark.Kind == "passed" || JustStarted()) return;

        await ShortPlans.SetCutAsync(media.Id, mark.Index, !mark.On);
    }

    public async ValueTask DisposeAsync()
    {
        _subscriptions.Dispose();

        PlaybackService.PositionChanged -= OnStateChanged;

        // The panel is built again on every return to the dashboard; an import left behind stays
        // pinned in the page for the rest of the session.
        try
        {
            if (_seekBar is not null)
                await _seekBar.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The circuit went away before the panel did; there is nothing left to release.
        }

        GC.SuppressFinalize(this);
    }

    [Flags]
    private enum Stale
    {
        None = 0,
        PlayNext = 1,
    }
}
