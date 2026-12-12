namespace KHost.UserInterface.Models;

/// <summary>The singer changeover modifier (<see cref="KHost.Abstractions.Models.Venue.VenueSettings.EstimatedWaitGapSeconds"/>):
/// the seconds added to an estimated wait for each singer ahead with a song queued.</summary>
public static class EstimatedWaitGap
{
    /// <summary>Off, then changeovers from half a minute to five.</summary>
    public static readonly IReadOnlyList<int> Choices = [0, 30, 60, 90, 120, 180, 240, 300];

    /// <summary>The choice nearest <paramref name="seconds"/> (the lower on a tie): how a hand-edited
    /// value is counted and shown, so the select never opens blank.</summary>
    public static int NearestChoice(int seconds) => Choices.MinBy(choice => Math.Abs((long)choice - seconds));

    /// <summary>A choice in words.</summary>
    public static string Label(int seconds) => seconds switch
    {
        0 => "Off",
        30 => "30 seconds",
        60 => "1 minute",
        90 => "1\u00BD minutes",
        _ => $"{seconds / 60} minutes",
    };
}
