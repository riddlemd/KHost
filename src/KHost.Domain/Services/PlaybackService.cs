using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using KHost.Common.Media;
using KHost.Domain.Services.Playback;
using KHost.Domain.Services.Ads;
using KHost.Domain.Services.ShortMode;

using KHost.Domain.Services.BreakMusic;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;

namespace KHost.Domain.Services;

/// <summary>The transport: what is loaded, playing, paused or stopped, and what follows a turn.</summary>
/// <remarks>The playhead is <see cref="PlaybackClock"/>'s, key/tempo/mix is
/// <see cref="LiveSoundController"/>'s, an ad's extras are <see cref="AdChannels"/>', and the way
/// out to the display is <see cref="DisplayLink"/>'s; this decides when each is used.</remarks>
public class PlaybackService : BaseService, IPlaybackService, IStartsWithTheHost, ISongVolumeControl, ICurrentAd, ISongLoading
{
    public sealed class ServiceOptions
    {
        public const string SectionName = "Playback";

        /// <summary>Collapses a burst of key, tempo, mix or lyric-setting changes into one stream
        /// rebuild, each a hole in the song.</summary>
        /// <remarks>Bound from <c>Playback:PitchSettleDelay</c>, the key it was first saved under.</remarks>
        [ConfigurationKeyName("PitchSettleDelay")]
        public TimeSpan RebuildSettleDelay { get; set; } = TimeSpan.FromMilliseconds(600);

        /// <summary>The least run-up a song whose words the screen draws is given before its first
        /// words; zero gives none.</summary>
        /// <remarks>Tops a short intro up to this, never adds to one already this long. Read when a
        /// song's words are sent, so a change applies from the next song.</remarks>
        public int LeadInGraceSeconds { get; set; }

        /// <summary>Whether the host adds lead-ins the timed lyrics left out.</summary>
        /// <remarks>A change reaches the song already up: see <see cref="TimedLyricsSettingsChanged"/>.</remarks>
        public bool DynamicLeadIns { get; set; }

        /// <summary>The silence before a line that earns it a host-added lead-in.</summary>
        public int DynamicLeadInPauseSeconds { get; set; } = LeadInGenerator.DefaultLongPauseSeconds;

        /// <summary>How long a replaced encode stays before deletion.</summary>
        /// <remarks>No second player exists mid-fetch, and a receiver reads a 404 body as media.</remarks>
        public TimeSpan StreamRetireGrace { get; set; } = TimeSpan.FromSeconds(8);

        /// <summary>The longest the playhead waits after a play for the display to say it is
        /// playing; zero never waits.</summary>
        /// <remarks>Bounded so a display that never reports still runs the song out.</remarks>
        public TimeSpan DisplayStartTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>The longest a song may take to be made ready for the display before its load or
        /// rebuild fails.</summary>
        /// <remarks>A minute: generous, since a plugin may convert the file first; it exists so a renderer that
        /// never answers fails one song rather than holding every later load behind it.</remarks>
        public TimeSpan RenderTimeout { get; set; } = TimeSpan.FromMinutes(1);
    }

    /// <summary>The time one load's steps before the song reaches the screen share between them
    /// (the plugin's play check, the audio tracks check, the lyrics read, the short version plan,
    /// the screen's load) before that song's load fails.</summary>
    /// <remarks>One budget per load, each step getting what the ones before it left, so a load can
    /// never wait this long once per step. A song never plays without what a step was asked for,
    /// so the step that runs it out fails the one song with an error naming it, rather than
    /// holding every later load and Play. An ad's load has a budget of its own. The encode has its
    /// own, longer limit (<see cref="ServiceOptions.RenderTimeout"/>) and is not counted.</remarks>
    internal static readonly TimeSpan PreLoadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a singer's song on a local screen may go without the screen saying it is
    /// playing before the song is stopped.</summary>
    /// <remarks>The screen reports every second while its page is alive, and sends nothing once the
    /// page has died or hung; without this the console ran the song on over a dead screen.</remarks>
    internal static readonly TimeSpan SilentScreenLimit = TimeSpan.FromSeconds(5);

    private readonly IMessageBroker _broker;

    // Serializes every path that builds a stream for the display or parks it: load, ad, session
    // sync, display loss and stream reopen. Connect and disconnect both arrive as fire-and-forget
    // continuations, so without it a reconnect's resume races the disconnect's pause.
    // Not re-entrant: nothing that holds it may reach LoadFromStartAsync or PlayAsync.
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    // Load and Play take turns. A play checked against the state and then sent after a newer load
    // went out told the screen to play the old song, and the newer load then left it holding a
    // stopped one, with the console reading Playing and skipping the play that load was owed.
    // Taken before _reloadLock, never while holding it.
    private readonly SemaphoreSlim _startLock = new(1, 1);

    // Interlocked only. Songs asked to load and not yet loaded. An ad asked for meanwhile is refused
    // at once rather than queued behind the load: the load is about to put up a song no ad may cut
    // short, and waiting would hold the ad service's start (and the ad button) behind the whole load.
    private int _loadsPending;

    // True for an ad's whole start. IsPlayingAd alone has a hole while one ad replaces another: the
    // first is cut before the second is up, and a Stop let through there ended the second mid-start.
    private volatile bool _adStarting;

    // Interlocked only. Moves each time a song's load takes the main channel, so an end begun before
    // it can tell that what is up now is not what it is ending.
    private long _loads;

    /// <summary>What an end is ending, taken when the end begins.</summary>
    /// <remarks>Read live instead, an end that a load (or another ad) overtook ended the song that
    /// slipped in: dequeued it unheard, or ran it out as an ad.</remarks>
    private readonly record struct Ending(Performance? Performance, AdPlayback? Ad, long Loads, SongTurn? Turn = null);

    /// <summary>How a singer's turn went, taken with its <see cref="Ending"/> for the night log.</summary>
    private sealed record SongTurn(Media? Media, string? SingerName, DateTime? StartedAt, TimeSpan Reached,
        TimeSpan? LastWordEnd, bool StoppedAfterLastLyric, bool RanToTheEnd);

    // When the loaded turn first played, UTC; null until it does. Cleared with each reset.
    private DateTime? _turnStartedAt;
    private readonly INightLog? _nightLog;

    private readonly AdGapForecast _adForecast;

    // Break music brought in under a singer's song as it ends, when crossfading; true once it was
    // asked back. Settled before anything else moves the bed, so the song's own end never starts it
    // a second time and the next song never finds it still starting underneath.
    private Task<bool>? _bedComingIn;

    private readonly PlaybackClock _clock;
    private readonly DisplayLink _link;
    private readonly AdChannels _ads;
    private readonly LiveSoundController _sound;

    /// <summary>Where the display's end is concluded: off the hub thread that reported it.</summary>
    /// <remarks>A seam so a test can hold that work back until the clock has concluded, which is the
    /// one interleaving the single-fire claim exists for and the thread pool will not reproduce.</remarks>
    internal Action<Func<Task>> DeferConclusion { get; set; } = work => _ = Task.Run(work);

    private IDisposable? _displaySubscription;
    private IDisposable? _lyricSettingsSubscription;

    // Where the loaded song's last sung word ends, for the outro stop and the crossfade; null with
    // nothing sung (or the words not read).
    private TimeSpan? _lastWordEnd;

    // Whether this song's words have been read (or are being read) for either: at load when one was
    // on, or the first tick after one is switched on mid-song.
    private bool _lastWordRead;

    /// <summary>Whether anything needs to know where the last word ends: the outro stop counts from it,
    /// and the crossfade waits for it.</summary>
    private bool LastWordWanted => OutroStopSeconds > 0 || _crossfadeIntoBreakMusic;

    /// <summary>Where the last word ends on the clock the song plays to: short time for a short version.</summary>
    private TimeSpan? LastWordEndPlayed => _lastWordEnd is { } end && ShortTimeline is { } timeline
        ? TimeSpan.FromSeconds(timeline.ToShort(end.TotalSeconds))
        : _lastWordEnd;

    // Set once the outro stop has been asked for, so a host who presses Play during its fade keeps
    // the song; a seek back before the stop point clears it.
    private bool _outroStopTaken;

    // Unguarded, like the transport state.
    private IAnalyticsActivity? _sessionActivity;

    // What the displays are playing for the current song, if anything. It carries the host-side
    // encode when the renderer started one, and nothing when the displays play the parts direct.
    // Built under _reloadLock; closed outside it. Swapped with Interlocked.Exchange only, so each
    // session is closed by whichever path took it out.
    private MediaRendition? _rendition;

    // Interlocked only. Moves on every reset, so a rebuild queued for the song before it can tell.
    private long _songGeneration;

    // Interlocked only. Which stop's fade is the live one; see StopAsync.
    private int _stopGeneration;

    // Unguarded, like the transport state.
    private PlaybackProgram _program = new PlaybackProgram.Idle();

    private readonly ISingerQueueService _singerQueueService;
    private readonly IPerformanceService _performanceService;
    private readonly IVenuesService _venuesService;
    private readonly IAnalyticsService _analytics;
    private readonly IMediaStreamService _mediaStreams;
    private readonly IMediaRendererService _renderers;
    private readonly IBreakMusicService _breakMusic;
    private readonly IOptionsMonitor<ServiceOptions> _optionsMonitor;
    private readonly IAudioTrackService _audioTracks;
    private readonly IMediaGateService _mediaGate;
    private readonly IFlashService _flash;
    private readonly ITimedLyricsService _timedLyrics;

    // Beta: short mode. Optional, so a host (or a test) without it plays every song in full.
    private readonly IShortModePlans? _shortPlans;
    private readonly IShortPlayback? _shortPlayback;
    private IDisposable? _shortPlansSubscription;
    private IDisposable? _venueSubscription;

    /// <summary>The selected venue's "Singer break crossfade", kept here because the ending is
    /// checked on every tick: read at each load and again whenever the venue changes or is saved.</summary>
    private volatile bool _crossfadeIntoBreakMusic;

    /// <summary>The selected venue's stop fade in milliseconds, kept for the same reason (the ending
    /// measures by it) and read at the same moments; the default until the venue is first read.</summary>
    private volatile int _stopFadeMilliseconds = (int)StopFade.Of(null).TotalMilliseconds;

    private TimeSpan VenueStopFade => TimeSpan.FromMilliseconds(_stopFadeMilliseconds);

    /// <summary>The selected venue's "Stop after the last lyric", in seconds (zero is off), read at the
    /// same moments: the playhead checks it on every tick, and a change reaches the song already up.</summary>
    private volatile int _outroStopSeconds;

    private int OutroStopSeconds => _outroStopSeconds;

    /// <summary>Where the selected venue starts backing on an unmixed song, read at the same moments.</summary>
    private volatile int _defaultBackingVolume = DefaultBacking.Of(null);
    private readonly TimeProvider _time;

    // Read per use rather than captured: the App Settings page writes the overlay live, and a
    // value snapshotted at startup would leave the console needing a restart to honour it.
    private ServiceOptions Options => _optionsMonitor.CurrentValue;

    public event EventHandler? PositionChanged;
    public event EventHandler<PerformanceEndedEventArgs>? PerformanceEnded;

    // The transport state below is unguarded: written from host calls, display events and conclusion
    // continuations alike, relying on their rarely overlapping.
    public Performance? CurrentPerformance { get; private set; }
    public Media? CurrentMedia { get; private set; }
    public string? CurrentSingerName { get; private set; }

    /// <summary>Whether the main channel is carrying an ad rather than a singer's song.</summary>
    public bool IsPlayingAd => _ads.IsPlaying;

    public bool SongIsLoading => Volatile.Read(ref _loadsPending) > 0;

    /// <inheritdoc />
    string? ICurrentAd.Title => _ads.Current is { } ad ? (ad.Visual ?? ad.Audio)?.Title : null;

    public PlaybackProgram CurrentProgram => _program;
    public PlaybackState State { get; private set; } = PlaybackState.Stopped;

    public TimeSpan Position
    {
        get => _clock.Position;
        private set => _clock.Position = value;
    }

    public Guid? CurrentlyPerformingUserId { get; private set; }
    public TimeSpan? StopFadeDuration { get; private set; }
    public int Pitch => _sound.Pitch;
    public int Tempo => _sound.Tempo;

    /// <summary>The named voices in the loaded file, empty for the ordinary single-track song.</summary>
    public IReadOnlyList<AudioTrack> AudioTracks => _sound.AudioTracks;

    public int LeadVolume => _sound.LeadVolume;
    public int BackingVolume => _sound.BackingVolume;
    public IReadOnlyDictionary<string, int> VoiceVolumes => _sound.VoiceVolumes;

    /// <summary>Song seconds per wall-clock second, from the open stream not the wanted tempo.</summary>
    /// <remarks>The room is still on the old rate until the stream reopens.</remarks>
    private double Rate => _rendition is { } rendition ? StreamRate.FromTempo(rendition.Tempo) : 1.0;

    public PlaybackService(
        ILogger<PlaybackService> logger,
        ISingerQueueService singerQueueService,
        IPerformanceService performanceService,
        IVenuesService venuesService,
        IAnalyticsService analytics,
        IMediaStreamService mediaStreams,
        IMediaRendererService renderers,
        IEnumerable<IDisplayProvider> displayProviders,
        IBreakMusicService breakMusic,
        IOptionsMonitor<ServiceOptions> options,
        IAudioTrackService audioTracks,
        IMediaGateService mediaGate,
        IFlashService flash,
        ITimedLyricsService timedLyrics,
        IMessageBroker broker,
        TimeProvider time,
        IShortModePlans? shortPlans = null,
        IShortPlayback? shortPlayback = null,
        AdGapForecast? adForecast = null,
        ISongVolumes? songVolumes = null,
        INightLog? nightLog = null)
        : base(logger)
    {
        _nightLog = nightLog;
        _adForecast = adForecast ?? new AdGapForecast();
        _shortPlans = shortPlans;
        _shortPlayback = shortPlayback;
        _time = time;
        _broker = broker;
        _singerQueueService = singerQueueService;
        _performanceService = performanceService;
        _venuesService = venuesService;
        _analytics = analytics;
        _mediaStreams = mediaStreams;
        _renderers = renderers;
        _breakMusic = breakMusic;
        _optionsMonitor = options;
        _audioTracks = audioTracks;
        _mediaGate = mediaGate;
        _flash = flash;
        _timedLyrics = timedLyrics;

        _link = new DisplayLink(displayProviders, logger);
        _clock = new PlaybackClock(time, logger, () => Options.DisplayStartTimeout, () => Rate, TickAsync);
        _ads = new AdChannels(mediaStreams, _link, logger, CloseSessionAsync);
        _sound = new LiveSoundController(
            performanceService, broker, _link, logger,
            () => Options.RebuildSettleDelay,
            () => CurrentPerformance,
            () => _rendition,
            () => ReopenStreamAsync(),
            () => CurrentPerformance is null ? null : CurrentMedia,
            songVolumes);

        foreach (var display in _link.All)
            display.PlaybackStatusChanged += OnDisplayStatusReceived;

        // The contract has no way to say either, so only the screens report them.
        foreach (var screen in _link.Screens)
        {
            screen.SongEnded += OnDisplaySongEnded;
            screen.HoldingBeforeSong += OnDisplayHolding;
        }

        // A display joining, rejoining or going away, screens included: each says so here.
        _displaySubscription = _broker.Subscribe<DisplaysChanged>(message => { _ = Task.Run(SyncDisplaySessionAsync); });

        // Words burned into the stream change only with a new encode; a display drawing them
        // itself hears the same message and re-reads them.
        _lyricSettingsSubscription = _broker.Subscribe<TimedLyricsSettingsChanged>((_, _) => AfterLyricSettingsChangeAsync());

        // A cut switched on the song playing takes effect at once, the playhead staying on the same moment.
        _shortPlansSubscription = _broker.Subscribe<ShortPlansChanged>(changed => RetimeShortVersion(changed.MediaId));

        _venueSubscription = _broker.Subscribe<SelectedVenueChanged>((_, _) => ReadVenueAsync());

        // What the room has now, so a stop before the first load (an ad) fades as the venue says.
        _ = ReadVenueAsync();
    }

    /// <summary>Takes the selected venue's playback settings: the ones the playhead checks on every
    /// tick, and the backing level a load starts at.</summary>
    private async Task ReadVenueAsync()
    {
        try
        {
            var settings = (await _venuesService.ReadSelectedVenueAsync())?.Settings;
            _crossfadeIntoBreakMusic = settings?.CrossfadeIntoBreakMusic == true;
            _stopFadeMilliseconds = (int)StopFade.Of(settings).TotalMilliseconds;
            _defaultBackingVolume = DefaultBacking.Of(settings);
            _outroStopSeconds = OutroStop.Of(settings);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not read the venue's playback settings; keeping crossfade {Crossfade}, stop fade {StopFade}, backing {Backing}",
                _crossfadeIntoBreakMusic, VenueStopFade, _defaultBackingVolume);
        }
    }

    /// <summary>The loaded song's short timeline; null when it plays in full.</summary>
    private ShortTimeline? ShortTimeline => CurrentMedia is { } media ? _shortPlayback?.TimelineFor(media.Id) : null;

    /// <summary>How long the loaded song plays: its short version's length when it has one.</summary>
    private TimeSpan? PlayedDuration(Media media)
        => _shortPlayback is { } shortPlayback ? shortPlayback.PlayedDuration(media) : media.Duration;

    /// <summary>Decides at load whether the song plays its short version, and tells the host when a
    /// turn marked Short cannot (Beta: short mode).</summary>
    /// <remarks>Only where the page mixes the stems itself — the written key and tempo on KHost's
    /// own screen — since that is where the jumps are made. A plan with every switch off still
    /// loads as pieces, so a cut switched back on mid-song can still be honoured.</remarks>
    private async Task TakeShortVersionAsync(Media media, DisplayLoad load, PreLoadBudget budget)
    {
        if (_shortPlayback is null) return;

        ShortTimeline? timeline = null;

        if (_shortPlans is { Enabled: true } plans && CurrentPerformance is { Short: true })
        {
            var pageMixes = load.StreamUrl is null && load.Stems.Count > 0;

            // Checked against the backing track it loaded with: one fetched again may differ, and
            // the old cuts would land in the wrong places.
            var plan = pageMixes
                ? await WithinPreLoadTimeoutAsync(budget, media, "the short version plan", token => plans.ReadForAsync(media, load.Stems, token))
                : plans.Read(media.Id);

            if (plan is null)
            {
                plans.Request(media);
                _flash.Show($"The short version of “{media.Title}” isn't ready yet, so it plays in full.", FlashType.Warning);
            }
            else if (!pageMixes)
            {
                _flash.Show($"“{media.Title}” plays in full: a short version needs the written key and tempo on KHost's own screen.", FlashType.Warning);
            }
            else if (plan.HasEdits)
            {
                timeline = plan.Timeline();
                Logger.LogInformation("Playing the short version of '{Title}': {Length:0.#} s of {Full:0.#} s",
                    media.Title, timeline.Length, plan.DurationSeconds);
            }
        }

        _shortPlayback.Set(timeline is null ? null : media.Id, timeline);
    }

    /// <summary>The playing song's switches changed: the same moment of the song, at its new short time.</summary>
    private void RetimeShortVersion(Guid mediaId)
    {
        if (_shortPlayback is null || _shortPlans is null || ShortTimeline is not { } before
            || CurrentMedia?.Id != mediaId || _shortPlans.Read(mediaId) is not { } plan)
            return;

        var after = plan.Timeline();
        var song = before.ToSong(Position.TotalSeconds);

        var wasRunning = State == PlaybackState.Playing;
        _clock.Stop();
        Position = TimeSpan.FromSeconds(after.ToShort(song));
        _clock.MarkTransportMoved();
        if (wasRunning) _clock.Start(restart: false);

        _shortPlayback.Set(mediaId, after);
        _broker.Announce(new PlaybackChanged());
    }

    /// <summary>The name to show, resolved once at load: a venue edit mid-song never renames it.</summary>
    private async Task<string?> NameForAsync(Performance performance)
    {
        var singer = _singerQueueService.Users.FirstOrDefault(user => user.Id == performance.SingerId)?.Name?.Trim();
        var recorded = performance.SungAs?.Trim();

        if (string.IsNullOrEmpty(recorded))
            return string.IsNullOrEmpty(singer) ? null : singer;

        if (string.IsNullOrEmpty(singer))
            return recorded;

        var venue = await _venuesService.ReadSelectedVenueAsync();

        return venue?.Settings.AllowAliases == true ? recorded : singer;
    }

    /// <summary>Whether the song has anywhere to come out — a screen, a television, anything.</summary>
    /// <remarks>Any connected display counts, not only a local screen: refusing to play with only a
    /// television attached would refuse the setup casting exists for.</remarks>
    public Task<bool> HasConnectedScreenAsync() => Task.FromResult(_link.IsConnected());

    public async Task LoadAsync(Performance performance, Media media)
    {
        Interlocked.Increment(ref _loadsPending);
        try
        {
            await _startLock.WaitAsync();
            try
            {
                await LoadInTurnAsync(performance, media);
            }
            finally
            {
                _startLock.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _loadsPending);
        }
    }

    private async Task LoadInTurnAsync(Performance performance, Media media)
    {
        // Broken was already unplayable in spirit; a download still in flight is the same refusal
        // for a different reason, so the check is against Ready rather than either status by name.
        if (media.Status != MediaStatus.Ready)
        {
            Logger.LogWarning("Load refused: media {MediaId} is {Status}, not Ready", media.Id, media.Status);
            return;
        }

        // A plugin can gate its own rendered content, refusing it without a live account; it is
        // refused like a non-Ready row, and the gate's reason is flashed since nothing else would say why.
        // Started with the load: every step below draws on it.
        var budget = new PreLoadBudget(PreLoadTimeout, _time);

        var gate = await WithinPreLoadTimeoutAsync(budget, media, "the plugin's play check",
            token => _mediaGate.EvaluateAsync(MediaAction.Play, media, token));
        if (!gate.Allowed)
        {
            Logger.LogInformation("Load refused: media {MediaId} is gated ({Reason})", media.Id, gate.Reason);
            if (!string.IsNullOrWhiteSpace(gate.Reason))
                _flash.Show(gate.Reason, FlashType.Warning);
            return;
        }

        // Before anything moves: an end already on its way leaves alone whatever this sets up.
        Interlocked.Increment(ref _loads);

        ResetState();
        await ReadVenueAsync();

        // Everything from here is undone if any step fails, not only the encode: a song left half
        // loaded would let Play run the clock over nothing and then dequeue the singer as if sung.
        try
        {
            // A song takes the room back from an ad still running. The still comes down with the card
            // below, but an ad's own audio is on the background channel, which nothing else clears.
            if (IsPlayingAd)
                await _ads.CancelAsync();

            // Before the load goes out, so a display takes the card down ahead of the song.
            _program = new PlaybackProgram.Playing(media, performance);

            // On load rather than on play: the host lines the next singer up while the room is still
            // listening to the bed, and a song that starts over the top of it is two songs at once.
            // A bed still coming in under the last song's ending lands first, or this suspend would
            // find it not yet playing and the bed would start under the new song.
            await SettleBedComingInAsync();
            await _breakMusic.SuspendAsync();

            CurrentPerformance = performance;
            CurrentMedia = media;
            CurrentSingerName = await NameForAsync(performance);
            Position = TimeSpan.Zero;

            // After ResetState, which cleared them: a performance carries how it was sung.
            _sound.TakeFrom(performance, _defaultBackingVolume);

            // Probed rather than stored: the answer costs one ffprobe, and a file replaced on disk
            // would otherwise keep whatever its tracks were called at import.
            _sound.TakeTracks(performance, await WithinPreLoadTimeoutAsync(budget, media, "the audio tracks check",
                token => _audioTracks.ReadTracksAsync(media.FilePath, token)));

            // Remembered for the file rather than the turn, and read before anything is rendered.
            await _sound.TakeSongVolumeAsync(media);

            // Only when wanted: reading the words is a second parse of the song beside the screen's.
            _lastWordRead = LastWordWanted;
            _lastWordEnd = _lastWordRead ? await LastWordEndAsync(media, budget) : null;

            _sessionActivity = _analytics.StartActivity(AnalyticActivities.Session);
            _sessionActivity.SetTag("media_id", media.Id);

            // The song's own doing, not the host moving them up: kept out of the night log.
            using (_nightLog?.Scope(recordAs: null))
                await _singerQueueService.MoveUserToStartAsync(performance.SingerId);
            _singerQueueService.LockTopSlot();

            Logger.LogInformation("Loading media '{Title}' for performance {PerformanceId}", media.Title, performance.Id);

            // A display that draws the words loads them itself, inside this call.
            await LoadFromStartAsync(media, budget);
        }
        catch (Exception ex)
        {
            _nightLog?.Record(new NightEvent
            {
                Kind = NightEventKind.LoadFailed,
                SingerId = performance.SingerId,
                MediaId = media.Id,
                SongTitle = media.Title,
                SongArtist = string.IsNullOrWhiteSpace(media.Artist) ? null : media.Artist,
                Note = ex is KHostException ? ex.Message : null,
            });

            // A load that dies here must still leave the console recoverable: remove stays disabled for
            // the current performance, play works for every row, and stop covers a state that never played.
            await AbandonLoadAsync();
            throw;
        }

        _broker.Announce(new PlaybackChanged());
    }

    /// <summary>Puts back what PlayAdAsync set up before it failed.</summary>
    /// <remarks>Nothing runs the clock for an ad that never loaded, so without this the ad holds the
    /// main channel and the bed until the next button press.</remarks>
    private async Task AbandonAdAsync(Ending ending)
    {
        // An ad this one replaced is still on the display; the card cannot come back over it. No
        // song is loaded here: an ad starts only with none (AcceptsAd, in turn).
        await _link.SendAsync(display => display.StopAsync(TimeSpan.Zero));

        await EndedAsync(ending);

        _broker.Announce(new PlaybackChanged());
    }

    /// <summary>Puts back what LoadAsync set up before it failed.</summary>
    /// <remarks>Deliberately not EndedAsync, since nothing was performed.</remarks>
    private async Task AbandonLoadAsync()
    {
        await CloseStreamAsync();

        CurrentPerformance = null;
        CurrentMedia = null;
        CurrentSingerName = null;
        _program = new PlaybackProgram.Idle();

        _singerQueueService.UnlockTopSlot();

        ResetState();

        // Guarded so a bed that will not come back cannot replace the load failure the host is
        // about to be shown with one about break music.
        try
        {
            await _breakMusic.RestoreAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not restore break music after a failed load");
        }

        _broker.Announce(new PlaybackChanged());
    }

    /// <summary>The simple case: one file, its own length, whatever audio it carries.</summary>
    public Task<bool> PlayAdAsync(Media media) => PlayAdAsync(new AdPlayback
    {
        Visual = media,
        Duration = media.Duration ?? TimeSpan.Zero,
    });

    /// <summary>Plays media on the main channel that is nobodys turn.</summary>
    /// <remarks>Never dequeues or rotates: retiring a singer for an ad would cost their song. Takes
    /// its turn with loads and plays, since it rewrites the same transport state across awaits.</remarks>
    public async Task<bool> PlayAdAsync(AdPlayback ad)
    {
        // Asked once before waiting for the turn, so a refusal never waits behind a load.
        if (!AcceptsAd(ad))
            return false;

        await _startLock.WaitAsync();
        try
        {
            // And again in turn: a song loaded while this waited is not cut short for an ad.
            if (!AcceptsAd(ad))
                return false;

            _adStarting = true;
            try
            {
                return await PlayAdInTurnAsync(ad);
            }
            finally
            {
                _adStarting = false;
            }
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>Whether <paramref name="ad"/> drives the main channel (a video), rather than a picture
    /// the display draws or nothing at all.</summary>
    private static bool PlaysOnMainChannel(AdPlayback ad) => ad.Visual is { } visual && !MediaFormats.IsImage(visual.Format);

    /// <summary>Whether the main channel carries nothing a display reports on: a still or a sound-only
    /// ad, which the host clock alone runs out.</summary>
    private bool MainChannelIsQuiet => _ads.Current is { } ad && !PlaysOnMainChannel(ad);

    /// <summary>Whether <paramref name="ad"/> may go out now: never over a singer's song, loaded or loading.</summary>
    private bool AcceptsAd(AdPlayback ad)
    {
        if (!_ads.Accepts(ad, performanceLoaded: CurrentPerformance is not null))
            return false;

        if (SongIsLoading)
        {
            Logger.LogWarning("Ad refused: a song is loading");
            return false;
        }

        return true;
    }

    private async Task<bool> PlayAdInTurnAsync(AdPlayback ad)
    {
        var playsOnMainChannel = PlaysOnMainChannel(ad);

        // Worked out before anything is touched: past here every outcome has an end of its own, and
        // a throw after the ad is up would leave it starting, with nothing to end it and Stop refused.
        PlaybackProgram program = ad.Visual switch
        {
            null => new PlaybackProgram.Idle(),
            { } video when playsOnMainChannel => new PlaybackProgram.Playing(video, null),
            { } still => new PlaybackProgram.AdStill(_mediaStreams.BuildImageUrl(still.Id), still.ImageScaling),
        };

        ResetState();

        // An ad over an ad replaces it. The first ad's own audio is on the background channel, which
        // only this hands back; left alone it plays on under the new ad and its stream is never closed.
        var replacedHadSound = false;

        if (_ads.Current is { } replaced)
        {
            replacedHadSound = replaced.HasOwnAudio();

            await _ads.CancelAsync();

            // A video is handed over by the next video's own load, but a still or a sound-only ad
            // drives nothing on the main channel: the video would play on under it, and its reports
            // and its end would run this ad's clock (which ignores the main channel from here).
            if (PlaysOnMainChannel(replaced) && !playsOnMainChannel)
            {
                await _link.SendAsync(display => display.StopAsync(TimeSpan.Zero));
                await CloseStreamAsync();
            }
        }

        // Only what the room can hear takes the room. A silent still leaves the bed playing under
        // it rather than dropping the venue into fifteen seconds of nothing.
        // A voiceover loads into the background channel the library bed plays on, so that bed is
        // stopped rather than kept playing silent under it (#24).
        if (ad.Audio is not null && _breakMusic is IYieldsTheBackgroundChannel bed)
            await bed.SuspendForBackgroundAudioAsync();
        else if (ad.HasOwnAudio())
            await _breakMusic.SuspendAsync();

        // The ad this one replaced took the room from the bed; a silent one gives it back now
        // rather than leaving the room with nothing to hear until it ends.
        else if (replacedHadSound)
            await RestoreBedAsync();

        CurrentMedia = ad.Visual;
        _ads.Current = ad;
        Position = TimeSpan.Zero;

        var ending = WhatIsEnding();

        if (!await HasConnectedScreenAsync())
        {
            Logger.LogWarning("Ad refused: no screens are connected");

            await EndedAsync(ending);
            _broker.Announce(new PlaybackChanged());
            return false;
        }

        Logger.LogInformation("Playing ad '{Title}'", ad.Visual?.Title ?? ad.Audio?.Title);
        _nightLog?.Record(new NightEvent { Kind = NightEventKind.AdPlayed, SongTitle = ad.Visual?.Title ?? ad.Audio?.Title });

        _program = program;

        try
        {
            if (playsOnMainChannel)
                await LoadFromStartAsync(ad.Visual!, new PreLoadBudget(PreLoadTimeout, _time));

            if (ad.Audio is { } audio)
                await _ads.PlayAudioAsync(audio, ad.AudioStart);
        }
        catch
        {
            await AbandonAdAsync(ending);
            throw;
        }

        _broker.Announce(new PlaybackChanged());

        if (!playsOnMainChannel)
        {
            // A still or an audio-only spot drives no media element on the main channel, so there
            // is nothing for the play path to start: the clock alone runs it out.
            State = PlaybackState.Playing;
            _clock.Start();

            _broker.Announce(new PlaybackChanged());
            return true;
        }

        // In turn already: PlayAsync would wait on the turn this holds.
        await PlayInTurnAsync();

        if (State == PlaybackState.Playing)
            return true;

        // A refusal leaves no screen to run the clock down and clear this, so the ad would hold
        // the main channel and keep the bed suspended behind it.
        await EndedAsync(ending);

        _broker.Announce(new PlaybackChanged());

        return false;
    }

    public async Task PlayAsync()
    {
        await _startLock.WaitAsync();
        try
        {
            await PlayInTurnAsync();
        }
        finally
        {
            _startLock.Release();
        }
    }

    private async Task PlayInTurnAsync()
    {
        // Media rather than performance: an ad is loaded the same way and has no singer.
        if (CurrentMedia is null || State == PlaybackState.Playing) return;

        // Playing during a stop's fade supersedes it, but the screens have already been told to
        // fade out and drop the media, so they need it handed back before being told to play.
        var supersedesStop = State == PlaybackState.Stopping;

        // Without a screen there is no audio or video, but the position timer would still run
        // the performance to completion and rotate the singer away, burning their turn.
        if (!await HasConnectedScreenAsync())
        {
            Logger.LogWarning("Play refused: no screens are connected");
            return;
        }

        CurrentlyPerformingUserId = CurrentPerformance?.SingerId;
        _clock.MarkTransportMoved();

        // Leaving Stopping here is what tells an in-flight StopAsync to abandon its completion.
        State = PlaybackState.Playing;
        StopFadeDuration = null;
        _clock.AwaitDisplayStart();
        _clock.Start();

        _analytics.RecordPlaybackStateTransition(PlaybackState.Playing);

        // The first play only: a pause and resume, or a park after a lost display, is the same turn.
        if (CurrentPerformance is not null)
            _turnStartedAt ??= _time.GetUtcNow().UtcDateTime;

        Logger.LogInformation("Playback started for user {UserId}", CurrentPerformance?.SingerId);

        if (supersedesStop && CurrentMedia is { } resumed)
        {
            Logger.LogInformation("Play superseded a stop; reloading the screens at {Position}", Position);

            // A replay behind the stream rebuilds it, as a reopen still in flight may be doing.
            await _reloadLock.WaitAsync();
            try
            {
                await ReplayOntoDisplayAsync(resumed, seekPast: TimeSpan.Zero);
            }
            finally
            {
                _reloadLock.Release();
            }

            // The song is kept, so the bed that came in under its fade goes back down.
            await CallBedBackAsync();
        }
        else
        {
            await _link.SendAsync(display => display.PlayAsync());
        }

        _broker.Announce(new PlaybackChanged());
    }

    public async Task SeekAsync(TimeSpan position)
    {
        // Loaded is enough. A song sits in Stopped until Play, and scrubbing before starting it
        // (to skip a long intro) is exactly when a host reaches for the bar.
        if (CurrentMedia is not { } media)
            return;

        var target = Clamp(position, PlayedDuration(media));

        // Scrubbed back out of the ending: the song goes on, and the bed comes in again when the
        // ending is reached a second time. A seek within the ending leaves it coming in.
        if (State == PlaybackState.Playing && !IsInTheEnding(target))
            await CallBedBackAsync();

        // A stream opened part-way through a song holds nothing before its own zero (a rate or mix change
        // rebuilds it at the playhead). Seeking back past that point clamps there, not to the true target.
        if (_rendition is { SeekableInPlace: false } open && target < open.StartOffset)
        {
            Logger.LogInformation("Seeking to {Position}, behind the stream; rebuilding it", target);

            await ReopenStreamAsync(target);
            return;
        }

        var wasPlaying = State == PlaybackState.Playing;

        // Stopped first: the tick would otherwise carry the old position over the new one.
        _clock.Stop();
        Position = target;

        // Back before the stop point, the outro is the room's again and earns its stop again.
        if (OutroStop.StopAt(LastWordEndPlayed, OutroStopSeconds) is { } stopAt && target < stopAt)
            _outroStopTaken = false;

        _clock.ReleaseHold();
        _clock.MarkTransportMoved();

        Logger.LogInformation("Seeking to {Position}", target);

        await _link.SendAsync(display => display.SeekAsync(target));

        if (wasPlaying)
            _clock.Start();

        _broker.Announce(new PlaybackChanged());
    }

    public Task SetPitchAsync(int semitones) => RefusedWhileShort() ? Task.CompletedTask : _sound.SetPitchAsync(semitones);

    public Task SetTempoAsync(int tempo) => RefusedWhileShort() ? Task.CompletedTask : _sound.SetTempoAsync(tempo);

    /// <summary>Key and tempo hand the song to a stream with no cuts in it, so a short version keeps
    /// the written ones (Beta: short mode).</summary>
    private bool RefusedWhileShort()
    {
        if (ShortTimeline is null) return false;

        _flash.Show("Key and tempo stay as written while the short version plays.", FlashType.Warning);
        return true;
    }

    public Task SetLeadVolumeAsync(int volume) => _sound.SetLeadVolumeAsync(volume);

    public Task SetBackingVolumeAsync(int volume) => _sound.SetBackingVolumeAsync(volume);

    public Task SetVoiceVolumeAsync(string voice, int volume) => _sound.SetVoiceVolumeAsync(voice, volume);

    public int SongVolume => _sound.SongVolume;

    public Task SetSongVolumeAsync(int volume) => _sound.SetSongVolumeAsync(volume);

    /// <summary>Rebuilds the song at the playhead when the words burned into it would now read
    /// differently, the same way a key change does.</summary>
    /// <remarks>Only for a display that asked for burned-in words and a song that has some: any
    /// other encode carries no words, and rebuilding it would be a hole in the song for nothing.</remarks>
    private async Task AfterLyricSettingsChangeAsync()
    {
        // An ad, or a song with nothing open, is left to ReopenStreamAsync to refuse, as a key change is.
        if (CurrentMedia is not { } media) return;

        // The offset moves the last word too, and the outro stop and the crossfade go by where the room sees it.
        if (CurrentPerformance is not null && LastWordWanted)
        {
            var lastWord = await LastWordEndAsync(media);
            if (ReferenceEquals(media, CurrentMedia))
                _lastWordEnd = lastWord;
        }
        else if (!LastWordWanted)
        {
            // Nothing re-reads it while both are off, so the words read before this change are
            // stale: switched back on later this song, they are read again.
            _lastWordRead = false;
        }

        if (!_link.DescribeTarget().BurnLyrics) return;

        TimedLyrics? words;
        try { words = await _timedLyrics.GetTimedLyricsAsync(media.FilePath); }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not re-read the words of '{Title}'; its stream is left as it is", media.Title);
            return;
        }

        // The test the burn-in itself makes: a timing with no pages burns nothing in.
        if (words is not { Pages.Count: > 0 } || !ReferenceEquals(media, CurrentMedia)) return;

        Logger.LogInformation("Lyric adjustments changed; rebuilding '{Title}' with its words redrawn", media.Title);

        _sound.ScheduleRebuild();
    }

    /// <summary>The words read started by <see cref="ReadLastWordIfSwitchedOn"/>, done once it has landed.</summary>
    internal Task LastWordReading { get; private set; } = Task.CompletedTask;

    /// <summary>The outro stop or the crossfade switched on mid-song (the dashboard toggles) applies to
    /// that song too: its words are read once, off the tick, and used as at load.</summary>
    private void ReadLastWordIfSwitchedOn()
    {
        // Kept so a test can wait for the read to land instead of guessing how long it takes.
        if (_lastWordRead || !LastWordWanted || CurrentPerformance is null
            || CurrentMedia is not { } media)
            return;

        _lastWordRead = true;
        LastWordReading = Task.Run(async () =>
        {
            var lastWord = await LastWordEndAsync(media);
            if (ReferenceEquals(media, CurrentMedia))
                _lastWordEnd = lastWord;
        });
    }

    /// <summary>Where the song's last sung word ends, from the words the screen is given.</summary>
    /// <remarks>Null, so the outro runs to the end, when the song has no timed words or they cannot
    /// be read: a song is never cut short on a guess.</remarks>
    /// <param name="budget">Read for a load: words that do not come within what is left of the
    /// load's budget fail the load rather than playing the song without them.</param>
    private async Task<TimeSpan?> LastWordEndAsync(Media media, PreLoadBudget? budget = null)
    {
        try
        {
            var words = budget is not null
                ? await WithinPreLoadTimeoutAsync(budget, media, "the lyrics", token => _timedLyrics.GetTimedLyricsAsync(media.FilePath, token))
                : await _timedLyrics.GetTimedLyricsAsync(media.FilePath);

            return OutroStop.LastWordEnd(words);
        }
        catch (Exception ex) when (ex is not KHostException)
        {
            Logger.LogWarning(ex, "Could not read the words of '{Title}'; its outro will not be cut short", media.Title);
            return null;
        }
    }

    /// <summary>Runs one step of a song's load, failing the load when the step has not answered
    /// within what is left of the load's <paramref name="budget"/>.</summary>
    /// <remarks>Waited on as well as told: a plugin may ignore the token. What the step answers late is
    /// dropped; the song is refused, never played without it.</remarks>
    /// <exception cref="KHostException">The step did not answer in time.</exception>
    private async Task<T> WithinPreLoadTimeoutAsync<T>(PreLoadBudget budget, Media media, string step, Func<CancellationToken, Task<T>> run)
    {
        using var deadline = new CancellationTokenSource(budget.Left, _time);
        using var charge = budget.Step();

        try
        {
            return await run(deadline.Token).WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            var seconds = (int)budget.Length.TotalSeconds;
            Logger.LogWarning("Load failed: {Step} for '{Title}' didn't answer within {Seconds} seconds", step, media.Title, seconds);

            throw new KHostException(
                $"Couldn't load “{media.Title}”: {step} didn't answer within {seconds} seconds.",
                "Try again, or pick another song. If it keeps happening, check the drive or the plugin the song comes from.",
                "KH-LOAD-TIMEOUT");
        }
    }

    private static TimeSpan Clamp(TimeSpan position, TimeSpan? duration)
    {
        if (position < TimeSpan.Zero) return TimeSpan.Zero;

        return duration is { } end && position > end ? end : position;
    }

    public async Task PauseAsync()
    {
        if (State != PlaybackState.Playing)
            return;

        State = PlaybackState.Paused;
        _clock.Stop();

        // A report already past the Playing check would otherwise land after this and move the
        // paused playhead, or undo a display loss's park at the start.
        _clock.MarkTransportMoved();

        _analytics.RecordPlaybackStateTransition(PlaybackState.Paused);

        Logger.LogInformation("Playback paused at {Position}", Position);

        await _link.SendAsync(display => display.PauseAsync());

        // Paused in the song's ending: the room waits on the song, not into the break.
        await CallBedBackAsync();

        _broker.Announce(new PlaybackChanged());
    }

    public async Task StopAsync()
    {
        if (State == PlaybackState.Stopping)
            return;

        // An ad still starting (cutting the ad it replaces, or its voiceover or video opening) is left
        // to its start, which has an end of its own for every outcome; stopped from here, the start
        // carried on into an ad that nothing would ever end. During a replace the console still shows
        // the first ad's Stop.
        if ((IsPlayingAd || _adStarting) && State == PlaybackState.Stopped)
            return;

        // Screens can only fade while frames are flowing, so a paused stop is instant on the
        // screen: showing "Fading out…" here would just stall the UI over a blanked screen.
        var fade = State == PlaybackState.Playing ? VenueStopFade : TimeSpan.Zero;

        // Same reasoning, asked of the device rather than the state: a receiver stops dead, and
        // the wait below would then be that many seconds of silence before the queue moves on.
        if (fade > TimeSpan.Zero && !_link.CanFade())
            fade = TimeSpan.Zero;

        // Hold CurrentPerformance/CurrentMedia until the screens have finished fading, so the
        // UI can show the song winding down instead of blanking while it is still audible.
        _clock.Stop();
        State = PlaybackState.Stopping;
        StopFadeDuration = fade > TimeSpan.Zero ? fade : null;

        // State alone cannot tell this stop from a later one: resume then stop again inside the
        // fade puts it back in Stopping, and this wait would end the later stop's fade early.
        var stop = Interlocked.Increment(ref _stopGeneration);

        Logger.LogInformation("Playback stopping (fade={Fade})", fade);

        // Only a stop that fades has anything to cross: an instant one ends where the bed starts.
        if (fade > TimeSpan.Zero)
            BringBedInUnderTheEnding("the song was stopped");

        _broker.Announce(new PlaybackChanged());

        try
        {
            await _link.SendAsync(display => display.StopAsync(fade));

            // An ad's voiceover is on the background channel, which that stop leaves alone: it fades
            // out with the picture, and its stream is closed once the stop has finished.
            if (fade > TimeSpan.Zero && _ads.Current is { Audio: not null })
                await _link.SendAsync(display => display.StopBackgroundAsync(fade));

            if (fade > TimeSpan.Zero)
                await Task.Delay(fade, _time);
        }
        finally
        {
            // Reached whatever the display did: left in Stopping, every later Stop returns at the
            // top and the song never ends.
            await FinishStopAsync(stop);
        }
    }

    private async Task FinishStopAsync(int stop)
    {
        // Play or Load during the fade supersedes this stop, and so does a later stop.
        if (State != PlaybackState.Stopping || Volatile.Read(ref _stopGeneration) != stop)
            return;

        _analytics.RecordPlaybackStateTransition(PlaybackState.Stopped);

        var ending = WhatIsEnding();
        ResetState();

        Logger.LogInformation("Playback stopped");

        await EndedAsync(ending);

        _broker.Announce(new PlaybackChanged());
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var display in _link.All)
                display.PlaybackStatusChanged -= OnDisplayStatusReceived;
            foreach (var screen in _link.Screens)
            {
                screen.SongEnded -= OnDisplaySongEnded;
                screen.HoldingBeforeSong -= OnDisplayHolding;
            }
            _displaySubscription?.Dispose();
            _displaySubscription = null;
            _lyricSettingsSubscription?.Dispose();
            _lyricSettingsSubscription = null;
            _shortPlansSubscription?.Dispose();
            _shortPlansSubscription = null;
            _venueSubscription?.Dispose();
            _venueSubscription = null;

            // _reloadLock is deliberately not disposed: a detached sync may still be holding
            // it at shutdown, and its Release would then throw.
            _clock.Stop();
        }
    }

    /// <summary>Hands the running song to a display on a session it has not had it on.</summary>
    /// <remarks>Keyed on session rather than device: a restarted receiver and a screen that dropped
    /// and came back are the same device having forgotten everything. A display with no session
    /// at all is the other half of the same news, and may mean the song has lost its way out.
    /// Internal so a test can wait for what a display change leads to.</remarks>
    internal async Task SyncDisplaySessionAsync()
    {
        var joined = _link.Joined;

        if (joined?.SessionId is null)
        {
            _link.ForgetSession();
            await HandleDisplayLossAsync();
            return;
        }

        await _reloadLock.WaitAsync();
        try
        {
            // Read inside the lock: DisplaysChanged is announced for discovery as well, so several
            // land close together and only one of them may claim the session.
            if (joined.SessionId is not { } session) return;

            if (!_link.TryClaimSession(session)) return;

            var media = CurrentMedia;

            // Mid-render (a load, or a song ending): whatever is rendering sends its own load, which
            // reaches this display too. Replaying here as well opens a second encode nothing
            // closes. A still or nothing at all is a picture, which the display draws for itself.
            if (_rendition is not { } rendition || media is null || MediaFormats.IsImage(media.Format)) return;

            // Stems alone reach only a display that mixes; anything else needs the encoded stream.
            var mixes = _link.DescribeTarget(joined).MixesStems;
            if (rendition.Url is not { Length: > 0 } && !(mixes && rendition.Stems.Count > 0)) return;

            // Reloading costs a spin-up; a running clock resumes the display behind the UI.
            _clock.Stop();

            Logger.LogInformation(
                "Display session is new; loading '{Title}' at {Position}", media.Title, Position);

            await ReplayOntoDisplayAsync(media, seekPast: rendition.StartOffset);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to sync a newly connected display");
        }
        finally
        {
            // Also covers the throwing path: a stopped clock under Playing freezes the UI.
            if (State == PlaybackState.Playing)
                _clock.Start(restart: false);

            _reloadLock.Release();
        }
    }

    private async Task HandleDisplayLossAsync()
    {
        await _reloadLock.WaitAsync();
        try
        {
            // An ad has no turn to wait on the play button for, and nothing would ever end one parked
            // at its start: the console has no Play for it and its clock is stopped. It ends as a
            // finished one does (the bed back, no dequeue, no rotation), and the room gets its card.
            if (IsPlayingAd && State is PlaybackState.Playing or PlaybackState.Paused)
            {
                if (await HasConnectedScreenAsync())
                    return;

                Logger.LogWarning("The display carrying an ad went away; ending the ad");

                var ending = WhatIsEnding();
                ResetState();
                await EndedAsync(ending);

                _broker.Announce(new PlaybackChanged());
                return;
            }

            if (State != PlaybackState.Playing)
                return;

            if (await HasConnectedScreenAsync())
                return;

            // A deliberate Turn Off, a switch or a host shutdown all leave no display joined too,
            // and read identically from here for any display; only the screen tracks which, so a
            // plugin display's own disconnect keeps logging as unexpected.
            if (_link.DisconnectWasRequested)
                Logger.LogInformation("The display carrying the song was disconnected; parking it at the start");
            else
                Logger.LogWarning("The display carrying the song went away mid-performance; parking it at the start");

            // Always back to zero, never picked up where it stopped. A receiver's idea of where it
            // was is its own — it buffers seconds ahead, reports a position it has not reached, and
            // comes back having forgotten the session — so resuming put the room somewhere nobody
            // asked for. Starting the turn again is the one outcome a host can predict, and it is
            // theirs to trigger: the song waits on the play button rather than lurching back to life.
            await PauseAsync();
            Position = TimeSpan.Zero;

            _broker.Announce(new PlaybackChanged());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to handle a display going away");
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    private void ResetState()
    {
        Interlocked.Increment(ref _songGeneration);

        _clock.Stop();
        _clock.Reset();

        _turnStartedAt = null;

        _sessionActivity?.Dispose();
        _sessionActivity = null;

        CurrentlyPerformingUserId = null;

        _lastWordEnd = null;
        _lastWordRead = false;
        _outroStopTaken = false;
        _shortPlayback?.Set(null, null);

        _sound.CancelPendingRebuild();

        State = PlaybackState.Stopped;
        StopFadeDuration = null;
        Position = TimeSpan.Zero;

        _sound.Clear(_defaultBackingVolume);
    }

    /// <summary>Throws when the encode will not start: there is no playback without it.</summary>
    private async Task<DisplayLoad> BuildLoadAsync(Media media, TimeSpan startOffset)
    {
        // Held, not closed: tearing down first would leave the room on buffered frames while the new one
        // spins up (or on nothing, if it fails). A failed rebuild costs the change, not the song.
        MediaRendition? built;

        // Not swallowed: without a rendition there is nothing to send, and pretending otherwise
        // leaves the room staring at a screen that never starts.
        try
        {
            // Bounded, since this runs under the reload lock: a renderer that never answers would
            // otherwise hold every later load, rebuild and rejoin behind it all night.
            using var deadline = new CancellationTokenSource(Options.RenderTimeout, _time);

            // The ad path reaches here and reads zero: PlayAdAsync resets the state first.
            var render = _renderers.RenderAsync(new MediaRenderRequest
            {
                FilePath = media.FilePath,
                StartOffset = startOffset,
                Pitch = Pitch,
                Tempo = Tempo,
                Mix = _sound.CurrentMix,
                Target = _link.DescribeTarget(),
            }, deadline.Token);

            try
            {
                // Waited on as well as told: a renderer may ignore the token.
                built = await render.WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                // Whatever it opens after giving up on it is nobody's to close but this.
                _ = render.ContinueWith(
                    late => CloseSessionAsync(late.Result.Session),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion,
                    TaskScheduler.Default);

                throw new TimeoutException($"No rendition after {Options.RenderTimeout}.");
            }
        }
        catch (Exception ex) when (ex is not KHostException)
        {
            throw new KHostException(
                $"KHost couldn't prepare “{media.Title}” for the screens, so nothing was sent to them.",
                "Check the file is still on the drive, then try again.",
                "KH-STREAM-OPEN",
                ex);
        }

        // Retires what is there now, not what was there before the build: a stop closing the song
        // mid-build has already taken that one, and whoever swaps a session out closes it, once.
        var superseded = Interlocked.Exchange(ref _rendition, built);
        if (!ReferenceEquals(superseded, built))
            RetireSession(superseded?.Session);

        return DescribeStream();
    }

    /// <summary>Opens <paramref name="media"/> at its start and hands it to the display.</summary>
    /// <param name="budget">What the load's steps have left; the screen's load is the last of them.</param>
    private async Task LoadFromStartAsync(Media media, PreLoadBudget budget)
    {
        // A rebuild past its settle may be mid-build: each retires what it replaces, and the one
        // finishing last would otherwise leave the room on the other's song.
        await _reloadLock.WaitAsync();
        try
        {
            var changes = _sound.Changes;

            var load = await BuildLoadAsync(media, TimeSpan.Zero);
            await TakeShortVersionAsync(media, load, budget);

            // Bounded, since this holds the reload lock and the start lock: a display that never
            // answers the load fails the song rather than every later load and Play.
            await WithinPreLoadTimeoutAsync(budget, media, "the screen", async _ =>
            {
                await LoadOntoDisplayAsync(load);
                return true;
            });

            // A key, tempo or mix change made while the song was opening found no stream to
            // rebuild, and the one just opened was built from the sound before it.
            if (_sound.Changes != changes)
                _sound.ScheduleRebuild();
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    /// <summary>Rebuilds since ffmpeg fixes its filter graph at start, which costs a short silence.</summary>
    private async Task ReopenStreamAsync(TimeSpan? at = null)
    {
        var song = Interlocked.Read(ref _songGeneration);

        await _reloadLock.WaitAsync();
        try
        {
            // Queued behind a load: the change was for the song before, and the new one opens as it should.
            if (Interlocked.Read(ref _songGeneration) != song)
                return;

            // A still holds no stream to rebuild, and an ad is nobody's song to transpose.
            if (CurrentMedia is not { } media || IsPlayingAd || _rendition is null)
                return;

            var position = at ?? Position;

            // Stopped first, as in SeekAsync: a tick mid-reload carries the old position past
            // the point the new stream is opening at.
            _clock.Stop();

            // Moves the playhead as well when a seek asked for this, so the bar answers the click
            // rather than waiting for the first report off the new stream.
            Position = position;

            Logger.LogInformation(
                "Reopening '{Title}' at {Position} pitched {Semitones:+#;-#;0} tempo {Tempo:+#;-#;0}%",
                media.Title, position, Pitch, Tempo);

            // Opened at the playhead, not opened at zero and seeked: the stream's own zero moves
            // with it, which is what StreamStartOffset carries to the screens.
            var load = await BuildLoadAsync(media, position);

            // Stopped or replaced while building: the encode is for a song that is gone, and handing
            // it over would put that song back on the display.
            if (Interlocked.Read(ref _songGeneration) != song)
            {
                await CloseStreamAsync();
                return;
            }

            await LoadOntoDisplayAsync(load);

            // A rendition of the whole song (stems) opens at the song's zero, not the playhead.
            if (_rendition is { } opened && position > opened.StartOffset)
                await _link.SendAsync(display => display.SeekAsync(position));

            // Re-read rather than captured before the rebuild: a host pause landing during it must
            // not be overridden by a Play the host never asked for.
            if (State != PlaybackState.Playing)
                return;

            // Set again because the old stream's reports moved the playhead during the rebuild.
            // Resumed where the new stream opens, never skipped ahead: the skip lands on segments
            // ffmpeg has not written, and the element starves. Covering the gap is the transport's
            // business — a screen keeps its old element playing until the new one has sound.
            Position = position;
            _clock.AwaitDisplayStart();

            await _link.SendAsync(display => display.PlayAsync());
        }
        catch (Exception ex)
        {
            // Never rethrown: this runs on the settle continuation, where nothing observes it.
            Logger.LogError(ex, "Failed to reopen the stream");
        }
        finally
        {
            // Also covers the throwing path: a stopped clock under Playing freezes the UI.
            if (State == PlaybackState.Playing)
                _clock.Start(restart: false);

            _reloadLock.Release();

            _broker.Announce(new PlaybackChanged());
        }
    }

    /// <summary>Hands the running stream to a display that has nothing loaded, and resumes it.</summary>
    /// <param name="seekPast">Where the stream itself opens; a playhead no further on needs no seek.</param>
    /// <remarks>A display that draws the words resends them inside the load, ahead of the seek.</remarks>
    private async Task ReplayOntoDisplayAsync(Media media, TimeSpan seekPast)
    {
        // A song parked at the start after a rebuild sits behind its stream, which holds nothing
        // before the playhead the rebuild opened it at: replayed as-is, the room resumes there.
        if (_rendition is { SeekableInPlace: false } open && Position < open.StartOffset)
        {
            Logger.LogInformation("Rebuilding the stream at {Position}, behind where it opens", Position);

            await LoadOntoDisplayAsync(await BuildLoadAsync(media, Position));
            seekPast = Position;
        }
        else
        {
            await LoadOntoDisplayAsync(DescribeStream());
        }

        var position = Position;

        if (position > seekPast)
            await _link.SendAsync(display => display.SeekAsync(position));

        // Re-read rather than captured before the awaits: a host pause or stop landing mid-replay
        // must win over a stale "was playing".
        if (State == PlaybackState.Playing)
        {
            _clock.AwaitDisplayStart();
            await _link.SendAsync(display => display.PlayAsync());
        }
    }

    private DisplayLoad DescribeStream() => new()
    {
        // Null when the display plays the parts directly and nothing was encoded for it. The two
        // are never both empty: a rendition with neither would be a song with nowhere to come from.
        StreamUrl = _rendition?.Url,
        StartOffset = _rendition?.StartOffset ?? TimeSpan.Zero,
        Tempo = _rendition?.Tempo ?? 0,
        Stems = _rendition?.Stems ?? [],
    };

    /// <remarks>Not under _reloadLock: a stop or a song's end would then wait out a rebuild's encode
    /// start or a slow receiver's load. The swap alone decides who closes the session.</remarks>
    private Task CloseStreamAsync() => CloseSessionAsync(Interlocked.Exchange(ref _rendition, null)?.Session);

    /// <summary>Lets a replaced session stand until whatever is still reading it has moved on.</summary>
    private void RetireSession(MediaStreamSession? stream)
    {
        if (stream is null) return;

        var grace = Options.StreamRetireGrace;

        if (grace <= TimeSpan.Zero)
        {
            _ = CloseSessionAsync(stream);
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(grace);
            await CloseSessionAsync(stream);
        }, CancellationToken.None);
    }

    /// <summary>Never throws: an orphaned ffmpeg is worth a warning, not the song.</summary>
    private async Task CloseSessionAsync(MediaStreamSession? stream)
    {
        if (stream is null) return;

        try { await _mediaStreams.CloseAsync(stream.Id); }
        catch (Exception ex) { Logger.LogWarning(ex, "Failed to close media stream {SessionId}", stream.Id); }
    }

    /// <summary>What is up now, for an end about to begin.</summary>
    private Ending WhatIsEnding(bool ranToTheEnd = false) => new(CurrentPerformance, _ads.Current, Interlocked.Read(ref _loads),
        CurrentPerformance is null
            ? null
            : new SongTurn(CurrentMedia, CurrentSingerName, _turnStartedAt, Position, _lastWordEnd, _outroStopTaken, ranToTheEnd));

    /// <summary>Whether something newer has taken the main channel since <paramref name="ending"/>
    /// began: a song's load, or (for an ad) another ad replacing it or a load cutting it.</summary>
    private bool Superseded(Ending ending)
        => Interlocked.Read(ref _loads) != ending.Loads
            || (ending.Ad is not null && !ReferenceEquals(_ads.Current, ending.Ad));

    private async Task EndedAsync(Ending ending)
    {
        // The bed may already be coming in under the ending; let it arrive before the restores
        // below, which then find it playing and leave it be.
        await SettleBedComingInAsync();

        // A load (or another ad) took the main channel while this end was on its way. What is up now
        // is that one's: nothing of it is cleared, closed or unlocked here, and the bed stays as it
        // put it. A song that was sung is still wrapped up; an ad leaves nothing behind it.
        if (Superseded(ending))
        {
            Logger.LogInformation("The end of {What} was overtaken by what started since; leaving that alone",
                ending.Ad is not null ? "an ad" : "a song");

            if (ending.Performance is { } overtaken)
                await WrapUpTurnAsync(ending, overtaken);

            return;
        }

        // Every path that finishes a performance runs through here, so it is the one place the
        // encode has to stop. An orphaned ffmpeg would keep burning CPU for a song nobody plays.
        // Taken out now, with the state below, so nothing started while this end awaits is closed.
        var rendition = Interlocked.Exchange(ref _rendition, null);

        CurrentPerformance = null;
        CurrentMedia = null;
        CurrentSingerName = null;
        _ads.Current = null;

        // A gap ad started below replaces this with its own.
        _program = new PlaybackProgram.Idle();

        if (ending.Ad is not null)
        {
            Logger.LogInformation("Ad finished");

            // Handed back before the bed is restored, or break music would reclaim the channel
            // while the ad's own voiceover was still playing on it.
            await _ads.ReleaseAudioAsync();
            await CloseSessionAsync(rendition?.Session);

            // A song loaded while the ad was being handed back put the bed down for itself, and
            // brought back now it would play under that song, until the song's own end.
            if (Interlocked.Read(ref _loads) != ending.Loads)
            {
                Logger.LogInformation("Break music left down: a song was loaded as the ad ended");
                return;
            }

            // So may another ad started meanwhile. One with sound put the bed down for itself, and
            // brought back now the bed would play under its voiceover (or replace it). A silent one
            // found this one's end already under way and left the bed down, so it comes back here
            // as for any silent ad.
            if (_ads.Current is { } overtaking && overtaking.HasOwnAudio())
            {
                Logger.LogInformation("Break music left down: an ad with sound started as the ad ended");
                return;
            }

            // No dequeue and no rotation: an ad is nobody's turn, and there is no slot to unlock
            // because none was ever locked for it.
            await RestoreBedAsync();
            return;
        }

        // Unlocked with the state cleared above, before the close is awaited: a load during the
        // close locks the slot for the next singer, which this must not then undo mid-song.
        _singerQueueService.UnlockTopSlot();

        await CloseSessionAsync(rendition?.Session);

        if (ending.Performance is not { } currentPerformance)
            return;

        await WrapUpTurnAsync(ending, currentPerformance);

        // The host may have loaded the next song while this one was being wrapped up above. Its
        // suspend found the bed already down, so it stays down for that song, whose own end
        // brings it back.
        if (_program is PlaybackProgram.Playing { Performance: not null })
        {
            Logger.LogInformation("Break music left down: the next song was loaded before it came back");
            return;
        }

        // The ad the gap started, not the one that ended: it was cleared above.
        if (_ads.Current is { } next)
        {
            // A silent ad (a still with no voiceover) runs over the bed, not over nothing. Starting one
            // only suspends the bed when it has its own sound, so only the ended song put it down.
            if (!next.HasOwnAudio())
                await RestoreBedAsync();

            return;
        }

        await RestoreBedAsync();
    }

    /// <summary>What follows a singer's turn: the song off the queue, the queue rotated, and the gap
    /// offered (an ad may take it).</summary>
    private async Task WrapUpTurnAsync(Ending ending, Performance performance)
    {
        Logger.LogInformation("Performance {PerformanceId} ended for user {UserId}", performance.Id, performance.SingerId);

        RecordTurn(ending.Turn, performance);

        // Each step below is guarded on its own: a transient database error on the dequeue would
        // otherwise skip the rotation, the gap's ad and the bed, leaving the room silent.

        // Dequeue first so rotation's songs-sung-tonight count includes the finished song.
        await CarryOnPastAsync(() => _performanceService.DequeueAsync(performance.SingerId, performance.Id),
            "take the finished song off the queue");
        await CarryOnPastAsync(() => _singerQueueService.RotateQueueAsync(performance.SingerId),
            "rotate the singer queue");

        // Raised before the bed comes back, and awaited, so an ad taking this gap is never
        // started underneath break music that was restored a moment earlier.
        await CarryOnPastAsync(() =>
        {
            var gap = new PerformanceEndedEventArgs();
            PerformanceEnded?.Invoke(this, gap);
            return gap.WhenFilledAsync();
        }, "fill the gap after the song");
    }

    /// <summary>Writes the turn into the night log: sung, or stopped early (before it started included).</summary>
    private void RecordTurn(SongTurn? turn, Performance performance)
    {
        if (_nightLog is null || turn is null) return;

        var length = turn.Media?.Duration;
        var played = turn.StartedAt is null ? TimeSpan.Zero : turn.Reached;
        var sung = turn.StartedAt is not null
            && NightLogRules.WasSung(turn.RanToTheEnd, turn.StoppedAfterLastLyric, turn.Reached, turn.LastWordEnd, length);

        _nightLog.Record(new NightEvent
        {
            Kind = sung ? NightEventKind.SongSung : NightEventKind.SongStopped,
            OccurredAt = turn.StartedAt ?? _time.GetUtcNow().UtcDateTime,
            SingerId = performance.SingerId,
            MediaId = performance.MediaId,
            SongTitle = turn.Media?.Title,
            SongArtist = string.IsNullOrWhiteSpace(turn.Media?.Artist) ? null : turn.Media.Artist,
            PlayedSeconds = (int)Math.Round(Math.Max(played.TotalSeconds, 0)),
            SongSeconds = length is { } full ? (int)Math.Round(full.TotalSeconds) : null,
            WaitSeconds = turn.StartedAt is { } started && performance.CreatedDate != default
                ? (int)Math.Max(0, Math.Round((started - performance.CreatedDate).TotalSeconds))
                : null,
            Note = NightLogNotes.ForSung(performance, _singerQueueService.Users.FirstOrDefault(u => u.Id == performance.SingerId)?.Name),
        });
    }

    /// <summary>One step of a song's end; a failure is logged and the end carries on.</summary>
    private async Task CarryOnPastAsync(Func<Task> step, string what)
    {
        try
        {
            await step();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to {What}; carrying on with the rest of the song's end", what);
        }
    }

    /// <summary>The song is over whatever the bed does, so a bed that will not come back is logged
    /// rather than failing the end that is announcing it.</summary>
    private Task RestoreBedAsync() => CarryOnPastAsync(() => _breakMusic.RestoreAsync(), "bring break music back");

    private Task LoadOntoDisplayAsync(DisplayLoad load)
    {
        _clock.MarkTransportMoved();
        _link.NoteLoading();

        return _link.SendAsync(display => display.LoadAsync(load));
    }

    /// <summary>Follows the position the display reached, not one the host asserts.</summary>
    /// <remarks>An HLS stream starts on a segment boundary, so an asserted clock is off from the
    /// first frame, and a receiver buffers seconds, so a free-running one ends a song too soon and
    /// rotates the singer away while the room still hears it. The timer only interpolates between
    /// these reports.</remarks>
    private void OnDisplayStatusReceived(object? sender, DisplayPlaybackStatus status)
    {
        if (State != PlaybackState.Playing || !status.IsPlaying) return;

        // Nothing on the main channel is this ad's: whatever reports there is not its clock.
        if (MainChannelIsQuiet) return;

        // The display carrying the song defines its clock; a report from any other is stale.
        if (!_link.IsCarrying(sender)) return;

        _clock.HeardFromScreen();
        _clock.FollowReport(status);
    }

    /// <summary>The screen is holding the song back before its start: the playhead stays at the
    /// song's zero until a report says the song itself is running.</summary>
    /// <remarks>State stays Playing, since the room is being led in, not paused.</remarks>
    private void OnDisplayHolding(object? sender, DisplayPlaybackStatus status)
    {
        if (State != PlaybackState.Playing) return;
        if (!_link.IsCarrying(sender)) return;

        _clock.HeardFromScreen();
        _clock.Hold(status);
    }

    /// <summary>Whether a singer's song on a local screen has had no word from the screen for
    /// <see cref="SilentScreenLimit"/> while it should be playing: the screen's page died or hung.</summary>
    /// <remarks>Only a local screen reports every second while it is alive, so only a song a screen
    /// carries is watched; a receiver reports when its player changes, which may be never. The
    /// silence is taken last, since taking it stops the watch for this song. Paused or stopping, the
    /// clock is stopped, and the clock answers no.</remarks>
    private bool HasTheScreenGoneSilent()
        => CurrentPerformance is not null
            && !IsPlayingAd
            && _link.CarryingIsScreen()
            && _clock.TryTakeScreenSilence(SilentScreenLimit);

    /// <summary>The display played the song out: concluded here as well as on the clock, whichever
    /// comes first, since a stream that stops short of the media's duration never runs the clock out.
    /// </summary>
    private void OnDisplaySongEnded(object? sender, DisplayPlaybackStatus status)
    {
        if (State != PlaybackState.Playing) return;
        if (MainChannelIsQuiet) return;
        if (!_link.IsCarrying(sender)) return;

        if (!_clock.TryTakeEnd(status, out var generation)) return;

        DeferConclusion(async () =>
        {
            try
            {
                await ConcludeAsync(generation, "the display reached the end");
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to conclude the song the display finished");
            }
        });
    }

    /// <summary>Retires the song that was playing under <paramref name="generation"/>, once.</summary>
    private async Task ConcludeAsync(long generation, string why)
    {
        if (!_clock.TryClaim(generation)) return;

        var ending = WhatIsEnding(ranToTheEnd: true);

        try
        {
            // As a stop does, so the song's last frame comes down; unfaded, the song being over.
            // Before EndedAsync, which may start a gap ad this would otherwise stop.
            await _link.SendAsync(display => display.StopAsync(TimeSpan.Zero));
        }
        finally
        {
            // Reached whatever the display did: only the reset releases the claim, and until it
            // does every later conclusion is refused and the song plays on with nothing to end it.
            // A load or ad that overtook this end has reset the clock for itself already, and a
            // second reset would clear what it set up.
            if (!Superseded(ending))
                ResetState();
        }

        Logger.LogInformation("Playback concluded: {Why}", why);

        await EndedAsync(ending);

        _broker.Announce(new PlaybackChanged());
    }

    /// <summary>The display was told to play and has said nothing since: its start may have been
    /// lost (a refused play, an output that stalled), so it is told again. Skipped while a start is
    /// under way, since that start sends its own play.</summary>
    private async Task AskTheDisplayToPlayAgainAsync()
    {
        if (State != PlaybackState.Playing || !await _startLock.WaitAsync(0))
            return;

        try
        {
            if (State != PlaybackState.Playing)
                return;

            Logger.LogWarning(
                "The screen hasn't said '{Title}' is playing {Seconds}s after Play; asking it to play again",
                CurrentMedia?.Title, (Options.DisplayStartTimeout / 2).TotalSeconds);

            await _link.SendAsync(display => display.PlayAsync());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to ask the screen to play again");
        }
        finally
        {
            _startLock.Release();
        }
    }

    internal async Task TickAsync()
    {
        if (!_clock.TryAdvance(out var generation, out var wait)) return;

        if (wait.HasFlag(DisplayStartWait.AskAgain))
            await AskTheDisplayToPlayAgainAsync();

        if (wait.HasFlag(DisplayStartWait.GaveUp))
        {
            Logger.LogWarning(
                "The screen still hasn't said '{Title}' is playing after {Seconds}s; running the clock without it",
                CurrentMedia?.Title, Options.DisplayStartTimeout.TotalSeconds);
        }

        if (HasPlaybackEnded())
        {
            await ConcludeAsync(generation, "the clock reached the media's duration");
            return;
        }

        if (HasTheScreenGoneSilent())
        {
            Logger.LogWarning("The screen has sent no playback report for {Seconds}s while '{Title}' played (its page crashed or hung); stopping the song",
                SilentScreenLimit.TotalSeconds, CurrentMedia?.Title);
            _flash.Show("Lost the screen, so the song was stopped.", FlashType.Warning);

            // The host's own Stop, off the tick as the outro stop is: it waits out its fade.
            DeferConclusion(async () =>
            {
                try
                {
                    await StopAsync();
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Failed to stop the song after losing the screen");
                }
            });
            return;
        }

        ReadLastWordIfSwitchedOn();

        if (HasOutroRunItsCourse())
        {
            _outroStopTaken = true;
            Logger.LogInformation("Stopping {Seconds}s into the outro, at {Position}", OutroStopSeconds, Position);

            // Off the tick: the stop waits out its fade, and the clock must not stall for it.
            DeferConclusion(async () =>
            {
                try
                {
                    await StopAsync();
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Failed to stop the song at the end of its outro");
                }
            });
        }

        if (IsInTheEnding(Position))
            BringBedInUnderTheEnding("the song is ending");

        // Not PlaybackChanged: the queue panels answer that one with a queue read and a media read
        // per singer, and at twice a second for a whole night that is the console's entire load.
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether a singer's song is within one stop fade of its end and its last word is sung,
    /// when the bed comes in under it.</summary>
    /// <remarks>The last word matters on a song sung right up to its end (AJR's "Karma"): one fade
    /// before the end, the bed came in over the last line. It now comes in at whichever is later,
    /// so it overlaps less, or follows the song. A song with no timed words keeps the fade alone, and
    /// so does one whose words are still being read.</remarks>
    private bool IsInTheEnding(TimeSpan position)
        => _crossfadeIntoBreakMusic
            && State == PlaybackState.Playing
            && CurrentPerformance is not null
            && VenueStopFade is var fade && fade > TimeSpan.Zero
            && CurrentMedia is { } media
            && PlayedDuration(media) is { } length
            && position >= length - fade
            && LastWordReading.IsCompleted
            && (LastWordEndPlayed is not { } lastWord || position >= lastWord);

    /// <summary>Brings break music in under a singer's song as it starts to end, when the host
    /// crossfades: once per ending, never into an ad's gap.</summary>
    private void BringBedInUnderTheEnding(string why)
    {
        if (!_crossfadeIntoBreakMusic || _bedComingIn is not null) return;
        // An ad never carries a performance, so this is a singer's song.
        if (CurrentPerformance is not { } performance) return;

        _bedComingIn = BringBedInAsync(performance.Id, why);
    }

    private async Task<bool> BringBedInAsync(Guid performanceId, string why)
    {
        try
        {
            // An ad in the gap keeps the order it always had: the ad, then the bed after it.
            if (await _adForecast.IsAdDueAfterAsync(performanceId))
            {
                Logger.LogInformation("Break music waits for the ad due after this song");
                return false;
            }

            Logger.LogInformation("Bringing break music in under the song's ending: {Why}", why);
            await _breakMusic.RestoreAsync();
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to bring break music in under the song's ending");
            return false;
        }
    }

    /// <summary>Waits for a bed coming in under the ending, if one is.</summary>
    /// <returns>Whether it was asked back.</returns>
    private async Task<bool> SettleBedComingInAsync()
    {
        var coming = Interlocked.Exchange(ref _bedComingIn, null);
        return coming is not null && await coming;
    }

    /// <summary>The song carries on after all (played again, paused, scrubbed back): the bed that
    /// came in under its ending goes back down.</summary>
    private async Task CallBedBackAsync()
    {
        if (!await SettleBedComingInAsync()) return;

        Logger.LogInformation("Break music back down: the song carries on");
        await _breakMusic.SuspendAsync();
    }

    /// <summary>Whether a singer's song has played the set time past its last word.</summary>
    private bool HasOutroRunItsCourse()
        => State == PlaybackState.Playing
            && CurrentPerformance is not null
            && !IsPlayingAd
            && !_outroStopTaken
            && OutroStop.StopAt(LastWordEndPlayed, OutroStopSeconds) is { } stopAt
            && Position >= stopAt;

    private bool HasPlaybackEnded()
    {
        // A still or a sound-only ad runs for the length its playlist entry gave it, which is not
        // any one file's (a still has a default, a voiceover may be a clip out of something far
        // longer); a video ad runs to its own end. A short version ends at its own length: the
        // position is short time.
        var duration = _ads.Current is { } ad ? AdChannels.RunsFor(ad)
            : CurrentMedia is { } media ? PlayedDuration(media)
            : null;

        return duration is { } d && Position >= d;
    }

    private static class AnalyticActivities
    {
        public const string Session = "playback.session";
    }
}
