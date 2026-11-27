using KHost.Abstractions.Models;

namespace KHost.Domain.Services.Displays;

/// <summary>An unsaved screen layout being edited in the venue dialog, shown on the screen while
/// the host asks for it. Nothing is saved; clearing puts the venue's saved layout back.</summary>
public interface IScreenLayoutDraftService
{
    /// <summary>The draft on show, or null when the screen shows the saved layout.</summary>
    ScreenLayout? Draft { get; }

    /// <summary>The venue the draft belongs to; a draft shows only while that venue is selected.</summary>
    Guid? VenueId { get; }

    /// <summary>Shows <paramref name="layout"/> on the screen in place of the saved one, until cleared.
    /// Call again on every edit; each call copies the layout.</summary>
    Task ShowAsync(Guid venueId, ScreenLayout layout);

    /// <summary>Puts the saved layout back. Harmless with no draft up.</summary>
    Task ClearAsync();
}

/// <summary>The draft layout was shown, changed or cleared.</summary>
public sealed record ScreenLayoutDraftChanged;
