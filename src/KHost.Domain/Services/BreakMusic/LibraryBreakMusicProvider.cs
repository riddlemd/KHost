using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using Microsoft.Extensions.Logging;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Displays.LocalScreen;
using System.Runtime.CompilerServices;

namespace KHost.Domain.Services.BreakMusic;

/// <summary>Break music from the host's library, sent to whatever the song is coming out of.</summary>
/// <remarks>It rides the second audio channel, which carries no timeline of its own.</remarks>
public class LibraryBreakMusicProvider : BaseService, IBreakMusicProvider, IPlaysOnTheBackgroundChannel, IDisposable
{
    /// <summary>How many picks in a row may be passed over, as not Ready or as not opening, before the
    /// bed gives up.</summary>
    private const int MaxPicks = 10;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly IMessageBroker _broker;
    private readonly IMediaPoolService _pools;
    private readonly IMediaService _media;
    private readonly IMediaStreamService _streams;
    private readonly IReadOnlyList<IDisplayProvider> _displays;

    // The one display that says when the bed ran out; the second channel has no timeline in the
    // contract, so this is the screens provider's own hook rather than anything a plugin raises.
    private readonly IReadOnlyList<LocalScreenDisplayProvider> _screens;
    private readonly IVenuesService _venues;

    // Read per start: the fade is the venue's, which a host can change mid-shift. Null rises over none.
    private readonly IBreakMusicSettings? _settings;

    private MediaStreamSession? _stream;
    // Volatile, not locked, for the readers outside _lock (CurrentTrack, ReadPlaybackAsync): a
    // SemaphoreSlim cannot be taken by a plain lock, and one reference read needs no more.
    private volatile BreakMusicTrack? _currentTrack;

    // Set when the host's paused track gave the element up to other audio (an ad's voiceover): the
    // element's end report is then the other audio's, and resuming must load the track again.
    // Changed under _lock; read without it by the end report, which asks again under the lock.
    private volatile bool _yielded;

    private Task PublishTrackChangedAsync()
        => _broker.PublishAsync(new BreakMusicTrackChanged(SourceName));

    public LibraryBreakMusicProvider(
        ILogger<LibraryBreakMusicProvider> logger,
        IMediaPoolService pools,
        IMediaService media,
        IMediaStreamService streams,
        IEnumerable<IDisplayProvider> displays,
        IVenuesService venues,
        IMessageBroker broker,
        IBreakMusicSettings? settings = null)
        : base(logger)
    {
        _settings = settings;
        _broker = broker;
        _pools = pools;
        _media = media;
        _streams = streams;
        _displays = [.. displays];
        _screens = [.. _displays.OfType<LocalScreenDisplayProvider>()];
        _venues = venues;

        foreach (var screens in _screens)
            screens.BackgroundTrackEnded += OnBackgroundTrackEnded;
    }


    public string DisplayName => "Library";
    public string SourceName => nameof(LibraryBreakMusicProvider);

    public BreakMusicTrack? CurrentTrack => _currentTrack;

    /// <summary>Stopped once the bed has ended with nothing after it; otherwise the host's own state stands.</summary>
    /// <remarks>Without it a bed that ran out would stay Playing on the console until the host
    /// pressed Stop. Null rather than Playing while a track is loaded, so a host's pause holds.</remarks>
    public Task<BreakMusicPlayback?> ReadPlaybackAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<BreakMusicPlayback?>(_currentTrack is null ? BreakMusicPlayback.Stopped : null);

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            // Rises over the break music fade, as every other provider's start does; a track
            // following another, or a skip, needs no rise.
            return await PlayNextAsync(cancellationToken, _settings?.FadeDuration ?? TimeSpan.Zero);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task PauseAsync(CancellationToken cancellationToken = default)
        => SendToDisplaysAsync(display => display.PauseBackgroundAsync());

    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!_yielded)
            {
                await SendToDisplaysAsync(display => display.PlayBackgroundAsync());
                return;
            }

            // The element holds another source's leftovers, or nothing: the paused track is loaded
            // again, from its start (the element knew where it was, and has forgotten).
            if (await ReloadYieldedTrackAsync(cancellationToken))
                return;

            // Gone from the library, or it will not open: the next track, as a skip would.
            if (!await PlayNextAsync(cancellationToken) && _currentTrack is not null)
            {
                _currentTrack = null;
                await PublishTrackChangedAsync();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task YieldWhilePausedAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_currentTrack is null)
                return;

            // Its encode serves nobody until the host resumes, and the resume opens it again.
            _yielded = true;
            await CloseStreamAsync();

            Logger.LogInformation("Paused break music gave the screen's background channel up; Play will load it again");
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Caller holds the lock and has seen <see cref="_yielded"/>.</summary>
    private async Task<bool> ReloadYieldedTrackAsync(CancellationToken cancellationToken)
    {
        if (_currentTrack?.MediaId is not { } mediaId || await _media.ReadAsync(mediaId) is not { Status: MediaStatus.Ready } media)
            return false;

        try
        {
            _stream = await _streams.OpenAsync(media.FilePath, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Break music could not load '{Title}' again; moving to the next track", media.Title);
            return false;
        }

        return await PlayOpenedAsync(media, TimeSpan.Zero);
    }

    public async Task StopAsync(TimeSpan? fadeDuration = null, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            // A bed that yielded the element has nothing on it to stop: what is there is the other
            // audio's (a voiceover still playing), which a stop here would cut.
            if (!_yielded)
                await SendToDisplaysAsync(display => display.StopBackgroundAsync(fadeDuration));

            _yielded = false;
            _currentTrack = null;

            await CloseStreamAsync();
        }
        finally
        {
            _lock.Release();
        }

        await PublishTrackChangedAsync();
    }

    public async Task SkipAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await PlayNextAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Deliberately nothing: this provider's audio rides the screen channel.</summary>
    /// <remarks>LocalScreenDisplayProvider sets that channel alongside the song's own.</remarks>
    /// <summary>Silenced on the screen that plays it, which keeps the track (and its encode) running
    /// so it comes back from where it got to.</summary>
    /// <returns>False with nothing playing, or on a display that can only stop it (a television).</returns>
    public async Task<bool> MuteAsync(TimeSpan fadeDuration, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_currentTrack is null)
                return false;

            if (ConnectedDisplay.Find(_displays) is not { Provider: IMutesBackground screen } connected)
                return false;

            try
            {
                await screen.MuteBackgroundAsync(true, fadeDuration, cancellationToken);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "Could not silence break music on {Provider}; it will be stopped instead", connected.Provider.Name);
                return false;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task UnmuteAsync(TimeSpan fadeDuration, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (ConnectedDisplay.Find(_displays) is { Provider: IMutesBackground screen })
                await screen.MuteBackgroundAsync(false, fadeDuration, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task SetVolumeAsync(float volume, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public void Dispose()
    {
        foreach (var screens in _screens)
            screens.BackgroundTrackEnded -= OnBackgroundTrackEnded;

        _lock.Dispose();

        GC.SuppressFinalize(this);
    }

    /// <summary>The bed track played out, so the pool owes another one.</summary>
    private void OnBackgroundTrackEnded(object? sender, EventArgs e)
    {
        // A yielded bed's element is playing someone else's audio: its end is not this track's.
        if (CurrentTrack is null || _yielded) return;

        _ = AdvanceAfterEndAsync();
    }

    private async Task AdvanceAfterEndAsync()
    {
        var ranOut = false;

        await _lock.WaitAsync();
        try
        {
            // Asked again now the lock is held: a stop (a song's suspend) may have taken it between
            // the end report and here, and a bed loaded now would auto-play under the singer.
            if (_currentTrack is null || _yielded) return;

            ranOut = !await PlayNextAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            ranOut = true;
            Logger.LogError(ex, "Failed to advance break music after a track ended");
        }
        finally
        {
            // The last track is over and nothing replaced it, so nothing is playing: the card and
            // the console must not go on naming it, and its encode has nobody to serve.
            if (ranOut)
            {
                // Already cleared, and said, by a pick that closed the stream and then found nothing
                // that would open.
                ranOut = _currentTrack is not null;
                _currentTrack = null;
                await CloseStreamAsync();
            }

            _lock.Release();
        }

        if (ranOut)
            await PublishTrackChangedAsync();
    }

    /// <summary>Caller holds the lock.</summary>
    private async Task<bool> PlayNextAsync(CancellationToken cancellationToken, TimeSpan fadeIn = default)
    {
        var venue = await _venues.ReadSelectedVenueAsync();

        if (venue?.Settings.BreakMusicPoolId is not { } poolId)
        {
            Logger.LogInformation("Break music not started: the venue has no pool chosen");
            return false;
        }

        // Set once the playing track's stream is closed for the next one: from then on, nothing
        // opening means the bed has stopped. A yielded bed closed its stream already.
        var closedPlaying = _yielded;

        // The pool picks by entry, not status, so one Broken or NotDownloaded row, or one file that
        // will not open, would otherwise end the bed the first time the rotation reached it. One
        // budget for both, so a pool of nothing but such tracks gives up rather than spinning.
        for (var pick = 0; pick < MaxPicks; pick++)
        {
            var entry = await _pools.SelectNextAsync(poolId, venue.Id);

            // A bed track is the entry's own media; the ad composition's extra parts mean nothing here.
            if (entry?.MediaId is not { } mediaId)
            {
                Logger.LogInformation("Break music not started: pool {PoolId} holds nothing playable", poolId);
                return closedPlaying ? await StoppedForNothingOpeningAsync() : false;
            }

            var media = await _media.ReadAsync(mediaId);

            if (media is null || media.Status != MediaStatus.Ready)
            {
                Logger.LogWarning("Break music skipped media {MediaId}: missing or not Ready", mediaId);
                continue;
            }

            // Closed before the next one opens, not after: an orphaned encode keeps burning CPU
            // for a track nobody is listening to.
            closedPlaying |= _stream is not null;
            await CloseStreamAsync();

            try
            {
                _stream = await _streams.OpenAsync(media.FilePath, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "Break music skipped '{Title}': its file would not open", media.Title);
                continue;
            }

            return await PlayOpenedAsync(media, fadeIn);
        }

        Logger.LogWarning("Break music not started: pool {PoolId} gave {Count} picks in a row that are not Ready or would not open", poolId, MaxPicks);
        return closedPlaying ? await StoppedForNothingOpeningAsync() : false;
    }

    /// <summary>Caller holds the lock and has just opened <see cref="_stream"/> for <paramref name="media"/>.</summary>
    private async Task<bool> PlayOpenedAsync(Media media, TimeSpan fadeIn)
    {
        var track = new BackgroundLoad { StreamUrl = _stream!.PlaylistUrl!, AutoPlay = true };
        var sent = await SendToDisplaysAsync(display => fadeIn > TimeSpan.Zero && display is IFadesInBackground fades
            ? fades.LoadBackgroundAsync(track, fadeIn)
            : display.LoadBackgroundAsync(track));

        if (!sent)
        {
            await CloseStreamAsync();
            return false;
        }

        // The element is this bed's again.
        _yielded = false;

        _currentTrack = new BreakMusicTrack
        {
            Title = media.Title,
            Artist = media.Artist,
            Duration = media.Duration,
            MediaId = media.Id,
        };

        Logger.LogInformation("Break music playing '{Title}'", media.Title);

        await PublishTrackChangedAsync();

        return true;
    }

    /// <summary>Caller holds the lock. The playing track's stream was closed for the next one and
    /// nothing replaced it, so the bed has stopped: the room, the card and the console say so.</summary>
    /// <returns>False, for the caller to return.</returns>
    private async Task<bool> StoppedForNothingOpeningAsync()
    {
        await SendToDisplaysAsync(display => display.StopBackgroundAsync());

        _yielded = false;
        _currentTrack = null;

        await PublishTrackChangedAsync();

        return false;
    }

    private async Task CloseStreamAsync()
    {
        var stream = _stream;
        _stream = null;

        if (stream is null) return;

        try { await _streams.CloseAsync(stream.Id); }
        catch (Exception ex) { Logger.LogWarning(ex, "Failed to close break music stream {SessionId}", stream.Id); }
    }

    /// <summary>False when nothing is connected, so there is nowhere for the break music to play.</summary>
    /// <remarks>A display that cannot take a second channel inherits the no-op defaults and is
    /// still counted: the track is playing as far as the room is concerned, and a card naming it
    /// would otherwise be suppressed by a television that simply cannot carry the bed.</remarks>
    private async Task<bool> SendToDisplaysAsync(
        Func<IDisplayProvider, Task> call,
        [CallerArgumentExpression(nameof(call))] string what = "")
    {
        if (ConnectedDisplay.Find(_displays) is not { } connected)
        {
            Logger.LogInformation("Break music has nowhere to play: nothing is connected");
            return false;
        }

        try
        {
            await call(connected.Provider);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to send {Call} to {Provider}", what, connected.Provider.Name);
            return false;
        }
    }
}
