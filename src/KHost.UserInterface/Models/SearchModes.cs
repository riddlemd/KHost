using KHost.Domain.Services.MediaProviders;

namespace KHost.UserInterface.Models;

/// <summary>The values a venue's Default search mode (<see cref="KHost.Abstractions.Models.Venue.VenueSettings.DefaultSearchMode"/>)
/// takes besides a loaded provider's <c>SourceName</c>.</summary>
public static class SearchModes
{
    /// <summary>Always start in the local library: what a venue that never chose does.</summary>
    /// <remarks>Equal to <see cref="LocalMediaProvider"/>'s own SourceName, so the search panel treats
    /// a configured default exactly like any other provider pick.</remarks>
    public const string Local = nameof(LocalMediaProvider);

    /// <summary>Start in whatever mode was last picked, kept per machine rather than per venue.</summary>
    public const string Remember = "Remember";

    /// <summary>The mode <paramref name="mode"/> names: blank (unset, or a cleared value) is
    /// <see cref="Local"/>, anything else trimmed.</summary>
    public static string OrDefault(string? mode) => string.IsNullOrWhiteSpace(mode) ? Local : mode.Trim();
}
