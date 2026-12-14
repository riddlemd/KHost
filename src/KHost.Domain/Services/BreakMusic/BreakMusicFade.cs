using KHost.Abstractions.Models;

namespace KHost.Domain.Services.BreakMusic;

/// <summary>How long break music fades down and back up: the selected venue's "Fade"
/// (<see cref="Venue.VenueSettings.BreakMusicFadeSeconds"/>), handed to every provider.</summary>
public static class BreakMusicFade
{
    /// <summary>What a venue that never chose fades over, and what plays with no venue selected.</summary>
    public const double DefaultSeconds = 1.5;

    /// <summary>The longest fade honoured, whatever a hand-edited setting says.</summary>
    public const double MaxSeconds = 60;

    /// <summary>The fades Edit Venue offers, shortest first; zero cuts at once.</summary>
    /// <remarks>Short: a singer taking the room waits out the fade before they are heard.</remarks>
    public static readonly IReadOnlyList<double> Choices = [0, 0.5, 1, 1.5, 2, 3, 4, 5];

    /// <summary>The fade <paramref name="settings"/> give: their own, else the default. Never negative,
    /// as the provider contract promises.</summary>
    public static TimeSpan Of(Venue.VenueSettings? settings)
        => TimeSpan.FromSeconds(Honoured(settings?.BreakMusicFadeSeconds ?? DefaultSeconds));

    /// <summary>Held within zero and <see cref="MaxSeconds"/>; a value naming no number is the default.</summary>
    public static double Honoured(double seconds)
        => double.IsNaN(seconds) ? DefaultSeconds : Math.Clamp(seconds, 0, MaxSeconds);

    /// <summary>The offered fade nearest <paramref name="seconds"/>.</summary>
    public static double NearestChoice(double seconds)
    {
        var honoured = Honoured(seconds);
        return Choices.MinBy(choice => Math.Abs(choice - honoured));
    }
}
