namespace KHost.Domain.Services;

/// <summary>Someone started or stopped counting down to idle removal; the queue redraws. Host-only:
/// not a plugin message.</summary>
/// <remarks>Not announced as the minutes pass: a reader showing the time redraws on its own clock.</remarks>
public sealed record IdleCountdownsChanged;

/// <summary>How long each singer with no songs has before the venue's rule
/// (<see cref="KHost.Abstractions.Models.Venue.VenueSettings.RemoveIdleSingersAfterMinutes"/>) takes them
/// out of the queue. Host-only: not a plugin contract.</summary>
/// <remarks>The same wait <see cref="IdleSingerRemover"/> removes by, so the two never disagree. Callable
/// from any thread.</remarks>
public interface IIdleSingerCountdown
{
    /// <summary>The time left, or null when the singer is not counting down: they have a song, are on
    /// the mic, selected or pinned, have left the queue, or the venue removes nobody.</summary>
    /// <remarks>Zero, never less, once the time is up and the next check has not yet removed them.</remarks>
    TimeSpan? TimeLeft(Guid singerId);
}
