using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Common.Display;

namespace KHost.Domain.Services.Displays;

/// <inheritdoc cref="IScreenLayoutDraftService"/>
internal sealed class ScreenLayoutDraftService(IMessageBroker broker) : IScreenLayoutDraftService
{
    private readonly Lock _gate = new();
    private ScreenLayout? _draft;
    private Guid? _venueId;

    public ScreenLayout? Draft
    {
        get { lock (_gate) return _draft?.Copy(); }
    }

    public Guid? VenueId
    {
        get { lock (_gate) return _venueId; }
    }

    public Task ShowAsync(Guid venueId, ScreenLayout layout)
    {
        lock (_gate)
        {
            _draft = layout.Copy();
            _venueId = venueId;
        }

        // Awaited: the dialog's next edit should land after this one is on its way to the screen.
        return broker.PublishAsync(new ScreenLayoutDraftChanged());
    }

    public Task ClearAsync()
    {
        lock (_gate)
        {
            if (_draft is null) return Task.CompletedTask;
            _draft = null;
            _venueId = null;
        }

        return broker.PublishAsync(new ScreenLayoutDraftChanged());
    }
}
