using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;
using KHost.Domain.Services;

namespace KHost.UserInterface.Services;

/// <summary>The song the Sound Board's song row belongs to.</summary>
public sealed record SongOnBoard(Guid MediaId, string Title, string Artist);

/// <summary>Which song the Sound Board's song row shows: the last song a singer sang, kept through
/// its outro, the applause and the next-singer card until the next singer's song starts.</summary>
public interface ISoundBoardSong
{
    /// <summary>Null until the first singer's song of the run.</summary>
    SongOnBoard? Current { get; }

    /// <summary>Raised when another song takes the row.</summary>
    event Action? Changed;
}

/// <inheritdoc cref="ISoundBoardSong" />
/// <remarks>Starts with the host (<see cref="IStartsWithTheHost"/>), so it knows the song even when
/// the board is opened after it. Break music and ads never change it: only a singer's song does.</remarks>
public sealed class SoundBoardSong : ISoundBoardSong, IStartsWithTheHost, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly IDisposable _subscription;
    private readonly Lock _lock = new();
    private SongOnBoard? _current;

    public SoundBoardSong(IMessageBroker broker, IServiceProvider services)
    {
        _services = services;
        _subscription = broker.Subscribe<PlaybackChanged>(_ => Refresh(announce: true));
    }

    public SongOnBoard? Current
    {
        get
        {
            // Nothing heard yet: a song may already be playing (the board opened mid-song).
            if (Volatile.Read(ref _current) is null) Refresh(announce: false);
            lock (_lock) return _current;
        }
    }

    public event Action? Changed;

    /// <remarks>Playback is resolved when needed, never in the constructor: it starts with the host
    /// too, and asking for it there closes a ring through the display providers.</remarks>
    private void Refresh(bool announce)
    {
        var playback = _services.GetService(typeof(IPlaybackService)) as IPlaybackService;
        if (playback is null || playback.IsPlayingAd || playback.CurrentPerformance is null || playback.CurrentMedia is not { } media)
            return;

        lock (_lock)
        {
            if (_current?.MediaId == media.Id) return;
            _current = new SongOnBoard(media.Id, media.Title, media.Artist);
        }

        if (announce) Changed?.Invoke();
    }

    public void Dispose() => _subscription.Dispose();
}
