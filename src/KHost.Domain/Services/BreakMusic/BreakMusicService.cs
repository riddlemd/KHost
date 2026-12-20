using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services.BreakMusic;

public class BreakMusicService : BaseService, IBreakMusicService, IYieldsTheBackgroundChannel, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly IMessageBroker _broker;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly List<IBreakMusicProvider> _providers;
    private readonly IOptionsMonitor<ServiceOptions> _options;
    private readonly IVenuesService? _venues;
    private readonly IFlashService? _flash;

    private IBreakMusicProvider? _activeProvider;

    public BreakMusicService(
        ILogger<BreakMusicService> logger,
        IEnumerable<IBreakMusicProvider> providers,
        IOptionsMonitor<ServiceOptions> options,
        IMessageBroker broker,
        IVenuesService? venues = null,
        IFlashService? flash = null)
        : base(logger)
    {
        _options = options;
        _venues = venues;
        _flash = flash;
        _broker = broker;
        _providers = [.. providers];

        _subscriptions.Add(broker.Subscribe<BreakMusicTrackChanged>(OnProviderTrackChanged));
    }

    public IReadOnlyList<IBreakMusicProvider> Providers => _providers;
    public IBreakMusicProvider? ActiveProvider => _activeProvider;

    // Matched on source name, like every lookup here, not the concrete type: that is the key App Settings
    // stores (unrenameable without a migration), and resolvable without constructing the provider.
    public IBreakMusicProvider? LibraryProvider => _providers.FirstOrDefault(p =>
        string.Equals(p.SourceName, nameof(LibraryBreakMusicProvider), StringComparison.OrdinalIgnoreCase));

    /// <summary>True while a song or an ad holds the room, kept here not asked of playback.</summary>
    private bool _roomTaken;

    /// <summary>True while the bed is suspended by silencing it rather than stopping it, so the
    /// restore brings back what was actually done, whatever the setting says by then.</summary>
    private bool _muted;

    public BreakMusicState State { get; private set; } = BreakMusicState.Stopped;

    public BreakMusicTrack? CurrentTrack => _activeProvider?.CurrentTrack;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _activeProvider = Resolve(AppProvider);

        Logger.LogInformation("Break music provider: {Provider}", _activeProvider?.SourceName ?? "none");

        await RunLockedAsync(() => AdoptProviderPlaybackAsync(cancellationToken), cancellationToken);

        _broker.Announce(new BreakMusicChanged());
    }

    /// <summary>Takes the provider's word for what is playing: it may outlive this process.</summary>
    /// <remarks>Starting at Stopped would lie while the room can still hear it.</remarks>
    private async Task AdoptProviderPlaybackAsync(CancellationToken cancellationToken)
    {
        if (_activeProvider is not { } provider)
            return;

        BreakMusicPlayback? playback;

        try
        {
            playback = await provider.ReadPlaybackAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // A provider that throws on a look must not stop the console coming up.
            Logger.LogWarning(ex, "Could not read what {Provider} is playing", provider.SourceName);
            return;
        }

        // Suspended is the host's own business and never comes back from a provider.
        var adopted = playback switch
        {
            BreakMusicPlayback.Playing => BreakMusicState.Playing,
            BreakMusicPlayback.Paused => BreakMusicState.Paused,
            BreakMusicPlayback.Stopped => BreakMusicState.Stopped,
            _ => State,
        };

        // Said once per change, not once per look. Startup and the watcher binding can both report
        // the same answer within a second, and a track-turnover look usually finds the transport unmoved.
        var changed = adopted != State;

        State = adopted;

        if (playback is not null && changed)
            Logger.LogInformation("{Provider} reports it is {Playback}", provider.SourceName, playback);
    }

    public async Task SetActiveProviderAsync(string sourceName, CancellationToken cancellationToken = default)
    {
        var next = Resolve(sourceName);

        if (next is null || ReferenceEquals(next, _activeProvider))
            return;

        // Stopped rather than handed over: the outgoing provider owns whatever it was playing, and
        // nothing else can stop another app once this one has let go of it.
        await StopAsync(cancellationToken);

        _activeProvider = next;

        _broker.Announce(new BreakMusicChanged());
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_activeProvider is not { } provider)
            return false;

        if (RoomIsTaken(nameof(StartAsync)))
            return false;

        var started = await RunLockedAsync(async () =>
        {
            if (!await provider.StartAsync(cancellationToken))
                return false;

            State = BreakMusicState.Playing;
            return true;
        }, cancellationToken);

        if (!started)
            return false;

        _broker.Announce(new BreakMusicChanged());
        return true;
    }

    public async Task PauseAsync(CancellationToken cancellationToken = default)
    {
        if (_activeProvider is not { } provider || State != BreakMusicState.Playing)
            return;

        await RunLockedAsync(async () =>
        {
            await provider.PauseAsync(cancellationToken);
            State = BreakMusicState.Paused;
        }, cancellationToken);

        _broker.Announce(new BreakMusicChanged());
    }

    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        if (_activeProvider is not { } provider || State != BreakMusicState.Paused)
            return;

        if (RoomIsTaken(nameof(ResumeAsync)))
            return;

        await RunLockedAsync(async () =>
        {
            await provider.ResumeAsync(cancellationToken);
            State = BreakMusicState.Playing;
        }, cancellationToken);

        _broker.Announce(new BreakMusicChanged());
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_activeProvider is not { } provider)
            return;

        await RunLockedAsync(async () =>
        {
            // A silenced bed is stopped like any other: the provider puts its level back.
            _muted = false;
            await provider.StopAsync(cancellationToken: cancellationToken);
            State = BreakMusicState.Stopped;
        }, cancellationToken);

        _broker.Announce(new BreakMusicChanged());
    }

    public async Task SkipAsync(CancellationToken cancellationToken = default)
    {
        if (_activeProvider is not { } provider || State == BreakMusicState.Stopped)
            return;

        // Skipping starts audio too, as the note below says, so it is refused for the same reason.
        if (RoomIsTaken(nameof(SkipAsync)))
            return;

        await RunLockedAsync(async () =>
        {
            await provider.SkipAsync(cancellationToken);

            // Skipping is a request to hear the next track, and every provider starts it. Left on
            // Paused, the bar would offer play while the room hears music; Suspended returns on its
            // own, not promoted.
            if (State == BreakMusicState.Paused)
                State = BreakMusicState.Playing;
        }, cancellationToken);

        _broker.Announce(new BreakMusicChanged());
    }

    /// <summary>Every state transition serializes through here, so two calls in flight cannot each
    /// read a state the other is about to overwrite. The caller announces once outside it — never
    /// under this lock, the same rule a broker publish follows.</summary>
    private async Task<T> RunLockedAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return await action();
        }
        finally
        {
            _lock.Release();
        }
    }

    private Task RunLockedAsync(Func<Task> action, CancellationToken cancellationToken)
        => RunLockedAsync(async () => { await action(); return true; }, cancellationToken);

    /// <summary>Every way the bed can reach the room goes through this: start, resume, skip.</summary>
    private bool RoomIsTaken(string action)
    {
        if (!_roomTaken)
            return false;

        Logger.LogInformation("Break music {Action} refused: something with its own audio has the room", action);

        return true;
    }

    public Task SuspendAsync(CancellationToken cancellationToken = default)
        => SuspendCoreAsync(backgroundChannelWanted: false, cancellationToken);

    public Task SuspendForBackgroundAudioAsync(CancellationToken cancellationToken = default)
        => SuspendCoreAsync(backgroundChannelWanted: true, cancellationToken);

    private async Task SuspendCoreAsync(bool backgroundChannelWanted, CancellationToken cancellationToken)
    {
        // Read once: a provider switch on another thread must not split the checks below.
        var provider = _activeProvider;

        // A bed on the channel the newcomer loads into can't be kept playing silent: the channel
        // keeps its mute for the next source, so the newcomer would play at nothing.
        var mustStop = backgroundChannelWanted && provider is IPlaysOnTheBackgroundChannel;

        // Before the provider check: whether anything is playing has no bearing on whether a
        // singer now has the room, and StartAsync has to refuse either way.
        _roomTaken = true;

        if (provider is null)
            return;

        var outcome = await RunLockedAsync(async () =>
        {
            // A second suspend (an ad in the gap after a song) would read the provider this service
            // stopped as Paused, and Restore would then leave the bed off for the rest of the night.
            if (State == BreakMusicState.Suspended)
            {
                // Muted for the song that just ended, and the voiceover now loads into that channel.
                if (!(mustStop && _muted))
                    return Suspension.None;

                _muted = false;
                if (await TryStopForSongAsync(provider, cancellationToken))
                    return Suspension.Suspended;

                // The stop would have put the channel's level back; it failed, and the channel keeps
                // its mute for the voiceover loading next, which would then play at nothing.
                await TryPutTheLevelBackAsync(provider, cancellationToken);

                State = BreakMusicState.Stopped;
                return Suspension.WouldNotStop;
            }

            // Asked before deciding: a provider driving another app can start, stop or pause
            // without this service hearing about it. Only what it cannot tell falls back to the
            // state kept here.
            await AdoptProviderPlaybackAsync(cancellationToken);

            // Only playback is interrupted. Paused and Stopped are where a host put it, and coming
            // back on the song's behalf would override them.
            if (State != BreakMusicState.Playing)
            {
                // But a paused bed on the voiceover's element cannot keep its place there: it lets
                // go, stays Paused, and loads again when the host presses Play.
                if (mustStop && State == BreakMusicState.Paused && provider is IPlaysOnTheBackgroundChannel channel)
                    await TryYieldWhilePausedAsync(channel, cancellationToken);

                return Suspension.None;
            }

            _muted = !mustStop
                && await DuringSongAsync() == BreakMusicDuringSong.KeepPlayingSilent
                && await TryMuteAsync(provider, cancellationToken);

            if (!_muted && !await TryStopForSongAsync(provider, cancellationToken))
            {
                // Stopped, not Suspended: the song's end would otherwise start it again, on top of
                // whatever the host does about it meanwhile.
                State = BreakMusicState.Stopped;
                return Suspension.WouldNotStop;
            }

            State = BreakMusicState.Suspended;
            return Suspension.Suspended;
        }, cancellationToken);

        if (outcome == Suspension.None)
            return;

        if (outcome == Suspension.WouldNotStop)
            _flash?.Show($"Break music didn't stop: pause it in {provider.DisplayName} if you can still hear it.", FlashType.Warning);
        else
            Logger.LogInformation(_muted
                ? "Break music silenced, still playing, for something with its own audio"
                : "Break music suspended for something with its own audio");

        _broker.Announce(new BreakMusicChanged());
    }

    private enum Suspension { None, Suspended, WouldNotStop }

    /// <summary>Caller holds the lock. At once, not over the fade: the voiceover follows. Never
    /// throws: the ad loads behind this.</summary>
    private async Task TryPutTheLevelBackAsync(IBreakMusicProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            await provider.UnmuteAsync(TimeSpan.Zero, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "{Provider} could not put the background channel's level back; the voiceover may be silent", provider.SourceName);
        }
    }

    /// <summary>Caller holds the lock. Never throws: the ad loads behind this.</summary>
    private async Task TryYieldWhilePausedAsync(IPlaysOnTheBackgroundChannel provider, CancellationToken cancellationToken)
    {
        try
        {
            await provider.YieldWhilePausedAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Paused break music could not give the background channel up; Play after the ad may need a skip");
        }
    }

    /// <summary>Caller holds the lock. False when the provider threw: the song loads behind this,
    /// and a provider that will not answer must not hold every song back.</summary>
    private async Task<bool> TryStopForSongAsync(IBreakMusicProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            await provider.StopAsync(await FadeAsync(), cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "{Provider} could not be stopped for the song; it may still be playing", provider.SourceName);
            return false;
        }
    }

    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        // Cleared first, and above the state check: the room is free again whether or not there
        // was a bed to bring back, and StartAsync below would otherwise refuse its own restore.
        _roomTaken = false;

        // Suspended is only ever reached from Playing, so this one check carries the whole rule:
        // a bed the host paused or stopped never entered this state and is left where they put it.
        if (State != BreakMusicState.Suspended)
            return;

        if (_muted && await UnmuteAsync(cancellationToken))
            return;

        if (await DuringSongAsync() == BreakMusicDuringSong.NewTrack && await SkipToNextTrackAsync(cancellationToken))
            return;

        // Started rather than resumed: the suspend stopped the provider outright, because a bed
        // held open across a whole song is an encode running for nobody. Awaited to completion
        // (and its own lock released) before this locks again, or the two would deadlock each other.
        if (await StartAsync(cancellationToken))
            return;

        await RunLockedAsync(() =>
        {
            State = BreakMusicState.Stopped;
            return Task.CompletedTask;
        }, cancellationToken);

        _broker.Announce(new BreakMusicChanged());
    }

    /// <summary>Brings a suspended bed back on the next track rather than the one it left.</summary>
    /// <returns>False when it is not plainly playing afterwards, so the caller starts it as usual: a
    /// bed left silent while the console shows Playing would be worse than hearing the old track.</returns>
    private async Task<bool> SkipToNextTrackAsync(CancellationToken cancellationToken)
    {
        if (_activeProvider is not { } provider)
            return false;

        var skipped = await RunLockedAsync(async () =>
        {
            try
            {
                await provider.SkipAsync(cancellationToken);

                // Null is a provider that cannot tell, which the skip contract says is playing.
                if (await provider.ReadPlaybackAsync(cancellationToken) is BreakMusicPlayback.Stopped or BreakMusicPlayback.Paused)
                    return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "{Provider} could not skip to a new track after the song; starting it instead", provider.SourceName);
                return false;
            }

            State = BreakMusicState.Playing;
            return true;
        }, cancellationToken);

        if (!skipped)
            return false;

        Logger.LogInformation("Break music back on a new track after the song");

        _broker.Announce(new BreakMusicChanged());
        return true;
    }

    /// <summary>Called as KHost closes: a bed kept silent under a singer is stopped, so another app is
    /// never left playing turned down to nothing. Anything else is left as it is: break music may
    /// outlive KHost on purpose.</summary>
    public async Task StopIfSilencedAsync(CancellationToken cancellationToken = default)
    {
        if (!_muted)
            return;

        Logger.LogInformation("Stopping break music kept silent under a song, as KHost closes");

        await StopAsync(cancellationToken);
    }

    /// <summary>Caller holds the lock. False sends the suspend down the ordinary stop.</summary>
    private async Task<bool> TryMuteAsync(IBreakMusicProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            return await provider.MuteAsync(await FadeAsync(), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "{Provider} could not go silent for the song; stopping it instead", provider.SourceName);
            return false;
        }
    }

    /// <summary>Brings a silenced bed back up from wherever it has got to.</summary>
    /// <returns>False when it is not plainly playing afterwards, so the caller starts it as usual. A
    /// failed unmute stops the provider first, which puts its level back.</returns>
    private async Task<bool> UnmuteAsync(CancellationToken cancellationToken)
    {
        if (_activeProvider is not { } provider)
            return false;

        var unmuted = await RunLockedAsync(async () =>
        {
            _muted = false;

            try
            {
                await provider.UnmuteAsync(await FadeAsync(), cancellationToken);

                // A playlist that ran out under the singer has nothing left to bring up.
                if (await provider.ReadPlaybackAsync(cancellationToken) is BreakMusicPlayback.Stopped or BreakMusicPlayback.Paused)
                    return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "{Provider} could not come back up after the song; starting it afresh", provider.SourceName);

                try
                {
                    await provider.StopAsync(cancellationToken: cancellationToken);
                }
                catch (Exception stopError) when (stopError is not OperationCanceledException)
                {
                    Logger.LogWarning(stopError, "{Provider} could not be stopped either", provider.SourceName);
                }

                return false;
            }

            State = BreakMusicState.Playing;
            return true;
        }, cancellationToken);

        if (!unmuted)
            return false;

        Logger.LogInformation("Break music back up after the song, where it had got to");

        _broker.Announce(new BreakMusicChanged());
        return true;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();

        _lock.Dispose();

        GC.SuppressFinalize(this);
    }

    private IBreakMusicProvider? Resolve(string? sourceName)
    {
        if (!string.IsNullOrWhiteSpace(sourceName))
        {
            var named = _providers.FirstOrDefault(p =>
                string.Equals(p.SourceName, sourceName, StringComparison.OrdinalIgnoreCase));

            if (named is not null)
                return named;

            Logger.LogWarning("Break music provider '{Source}' is not loaded; falling back", sourceName);
        }

        // Named rather than "whichever registered first": plugins register after the domain
        // today, but that ordering is not something the default should rest on.
        return LibraryProvider ?? _providers.FirstOrDefault();
    }

    /// <summary>The mode App Settings names for every venue; null until it has been saved there.</summary>
    private string? AppProvider
        => string.IsNullOrWhiteSpace(_options.CurrentValue.Provider) ? null : _options.CurrentValue.Provider.Trim();

    private void OnProviderTrackChanged(BreakMusicTrackChanged message)
    {
        // Only the active provider speaks for the console; another one still winding
        // down would otherwise redraw the panel with its own track.
        if (message.ProviderSourceName != _activeProvider?.SourceName)
            return;

        // Off the broker's chain, not awaited: handlers run one at a time, and ScreenConnected arrives on
        // the SignalR hub thread already holding a lock. Asking another app here could stall registration.
        _ = Task.Run(async () =>
        {
            // The transport may have moved as well as the track: a host pausing in the other app
            // looks like this. Suspended is left alone, since the song that suspended it is still playing.
            // Asked under the lock: the suspend's own stop announces before the state reads Suspended.
            await RunLockedAsync(
                () => State == BreakMusicState.Suspended ? Task.CompletedTask : AdoptProviderPlaybackAsync(CancellationToken.None),
                CancellationToken.None);

            _broker.Announce(new BreakMusicChanged());
        });
    }

    /// <summary>The selected venue's choice, read when it acts, so a venue switch or save applies at
    /// the next song. No venue is today's behaviour.</summary>
    private async Task<BreakMusicDuringSong> DuringSongAsync()
        => (await ReadVenueSettingsAsync())?.BreakMusicDuringSong ?? BreakMusicDuringSong.SameTrack;

    /// <summary>The selected venue's break music fade, read when it acts, so a venue switch or save
    /// applies at the next fade. No venue fades the default.</summary>
    private async Task<TimeSpan> FadeAsync()
        => BreakMusicFade.Of(await ReadVenueSettingsAsync());

    /// <summary>A venue that cannot be read counts as none: a song starting or ending must not fail
    /// over how the bed fades.</summary>
    private async Task<Venue.VenueSettings?> ReadVenueSettingsAsync()
    {
        if (_venues is null)
            return null;

        try
        {
            return (await _venues.ReadSelectedVenueAsync())?.Settings;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not read the venue's break music settings; using the defaults");
            return null;
        }
    }

    public sealed class ServiceOptions
    {
        public const string SectionName = "BreakMusic";

        /// <summary>The <see cref="IBreakMusicProvider.SourceName"/> every venue plays from.</summary>
        public string? Provider { get; set; }

    }
}
