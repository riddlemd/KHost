namespace KHost.Domain.Services;

/// <summary>The rules a venue's fade length follows: a default, a longest honored, and the lengths
/// Edit Venue offers. Shared by <see cref="Playback.StopFade"/> and <see cref="BreakMusic.BreakMusicFade"/>.</summary>
internal sealed record FadeChoices(double DefaultSeconds, double MaxSeconds, IReadOnlyList<double> Choices)
{
    /// <summary>The fade a venue's own <paramref name="seconds"/> give, else the default.</summary>
    public TimeSpan Of(double? seconds) => TimeSpan.FromSeconds(Honored(seconds ?? DefaultSeconds));

    /// <summary>Held within zero and <see cref="MaxSeconds"/>; a value naming no number is the default.</summary>
    public double Honored(double seconds)
        => double.IsNaN(seconds) ? DefaultSeconds : Math.Clamp(seconds, 0, MaxSeconds);

    /// <summary>The offered fade nearest <paramref name="seconds"/>.</summary>
    public double NearestChoice(double seconds)
    {
        var honored = Honored(seconds);
        return Choices.MinBy(choice => Math.Abs(choice - honored));
    }
}
