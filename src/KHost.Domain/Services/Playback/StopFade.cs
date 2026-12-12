using KHost.Abstractions.Models;

namespace KHost.Domain.Services.Playback;

/// <summary>How long a stop fades a song out: the selected venue's "Stop fade"
/// (<see cref="Venue.VenueSettings.StopFadeSeconds"/>), which the Stop button, the stop after the
/// last lyric and the singer break crossfade all take.</summary>
public static class StopFade
{
    /// <summary>What a venue that never chose fades over, and what plays with no venue selected.</summary>
    public const double DefaultSeconds = 5;

    /// <summary>The longest fade honoured, whatever a hand-edited setting says.</summary>
    public const double MaxSeconds = 600;

    /// <summary>The fades Edit Venue offers, shortest first; zero is no fade at all.</summary>
    /// <remarks>The stop waits out the whole fade before the queue moves on, so a long one is dead air.</remarks>
    public static readonly IReadOnlyList<double> Choices = [0, 1, 2, 3, 4, 5, 6, 8, 10, 15, 20, 30];

    /// <summary>The fade <paramref name="settings"/> give: their own, else the default.</summary>
    public static TimeSpan Of(Venue.VenueSettings? settings)
        => TimeSpan.FromSeconds(Honoured(settings?.StopFadeSeconds ?? DefaultSeconds));

    /// <summary>Held within zero (no fade) and <see cref="MaxSeconds"/>; a value naming no number
    /// is the default.</summary>
    public static double Honoured(double seconds)
        => double.IsNaN(seconds) ? DefaultSeconds : Math.Clamp(seconds, 0, MaxSeconds);

    /// <summary>The offered fade nearest <paramref name="seconds"/>.</summary>
    public static double NearestChoice(double seconds)
    {
        var honoured = Honoured(seconds);
        return Choices.MinBy(choice => Math.Abs(choice - honoured));
    }
}
