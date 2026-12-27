using KHost.Abstractions.Models;

namespace KHost.Domain.Services;

/// <summary>How long the singing has to stop before the next line gets a host-added lead-in: the
/// selected venue's "Lead-in after a pause of" (<see cref="Venue.VenueSettings.DynamicLeadInPauseSeconds"/>),
/// read only while its <see cref="Venue.VenueSettings.DynamicLeadIns"/> is on.</summary>
public static class LeadInPause
{
    /// <summary>What a venue that never chose waits for, and what applies with no venue selected.</summary>
    public const int DefaultSeconds = LeadInGenerator.DefaultLongPauseSeconds;

    /// <summary>The pauses Edit Venue offers, shortest first.</summary>
    public static readonly IReadOnlyList<int> Choices = [1, 2, 3, 4, 5];

    /// <summary>The pause <paramref name="settings"/> give: their own, else the default, held to the choices.</summary>
    public static int Of(Venue.VenueSettings? settings) => Honoured(settings?.DynamicLeadInPauseSeconds ?? DefaultSeconds);

    /// <summary>Held within the shortest and longest choice, so a hand-edited value never puts a marker
    /// on every line or on none.</summary>
    public static int Honoured(int seconds) => Math.Clamp(seconds, Choices[0], Choices[^1]);

    /// <summary>The pause to add lead-ins at for <paramref name="settings"/>, or null while dynamic
    /// lead-ins are off there (or no venue is selected).</summary>
    public static int? WhenOn(Venue.VenueSettings? settings) => settings is { DynamicLeadIns: true } ? Of(settings) : null;

    /// <summary>Stores <paramref name="seconds"/> held to the choices; the default is stored as unset, so
    /// an untouched venue keeps following it.</summary>
    public static void Set(Venue.VenueSettings settings, int seconds)
    {
        var honoured = Honoured(seconds);
        settings.DynamicLeadInPauseSeconds = honoured == DefaultSeconds ? null : honoured;
    }
}
