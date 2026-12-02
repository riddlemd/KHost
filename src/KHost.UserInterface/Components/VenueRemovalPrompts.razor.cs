using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>The two "ask before removing" ticks a venue carries, shared by the venue dialog and the
/// setup wizard, which bind them on different models.</summary>
public partial class VenueRemovalPrompts
{
    /// <summary>Ask before a singer is taken off the queue.</summary>
    [Parameter] public bool Singer { get; set; }

    [Parameter] public EventCallback<bool> SingerChanged { get; set; }

    /// <summary>Ask before a queued song is taken off.</summary>
    [Parameter] public bool Song { get; set; }

    [Parameter] public EventCallback<bool> SongChanged { get; set; }
}
