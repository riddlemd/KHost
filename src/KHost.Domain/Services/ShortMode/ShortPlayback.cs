using KHost.Abstractions.Messaging;

namespace KHost.Domain.Services.ShortMode;

/// <summary>Announced when the loaded song's short timeline is set, changed or cleared.</summary>
public sealed record ShortPlaybackChanged;

/// <summary>The loaded song's short timeline, for everything that shows or sends it (Beta: short mode).</summary>
/// <remarks>Set by playback when a song loads as its short version and cleared when it ends. The
/// local screen reads it to send the pieces and move the words onto short time; the console reads
/// it for the length and the cut marks. Null whenever the song plays in full.</remarks>
public interface IShortPlayback
{
    /// <summary>The short timeline the loaded song plays to; null when it plays in full.</summary>
    ShortTimeline? Current { get; }

    /// <summary>The song <see cref="Current"/> belongs to.</summary>
    Guid? MediaId { get; }

    /// <summary>Replaces both, announcing <see cref="ShortPlaybackChanged"/> when anything changed.</summary>
    void Set(Guid? mediaId, ShortTimeline? timeline);
}

/// <inheritdoc />
public sealed class ShortPlayback(IMessageBroker broker) : IShortPlayback
{
    private readonly Lock _gate = new();
    private (Guid? MediaId, ShortTimeline? Timeline) _current;

    public ShortTimeline? Current { get { lock (_gate) return _current.Timeline; } }

    public Guid? MediaId { get { lock (_gate) return _current.MediaId; } }

    public void Set(Guid? mediaId, ShortTimeline? timeline)
    {
        if (timeline is null) mediaId = null;

        lock (_gate)
        {
            if (_current.MediaId == mediaId && ReferenceEquals(_current.Timeline, timeline)) return;
            _current = (mediaId, timeline);
        }

        broker.Announce(new ShortPlaybackChanged());
    }
}
