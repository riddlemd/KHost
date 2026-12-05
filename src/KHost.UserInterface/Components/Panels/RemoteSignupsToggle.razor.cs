using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The lock on remote sign-ups (<see cref="IRemoteSignups"/>), in the singer queue's header:
/// closes or reopens them mid-show. The console's own state, open again at every launch.</summary>
public partial class RemoteSignupsToggle : IDisposable
{
    [Inject] private IRemoteSignups Signups { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<RemoteSignupsToggle> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private bool _open;
    private bool _saving;

    private string Title => _open
        ? "Remote sign-ups: open — click to close"
        : "Remote sign-ups: closed — click to open";

    protected override void OnInitialized()
    {
        // Announced as the selected venue changing (see RemoteSignups); also covers another console window.
        _subscriptions.Add(Broker.Subscribe<SelectedVenueChanged>(_ => InvokeAsync(() =>
        {
            _open = Signups.IsOpen;
            StateHasChanged();
        }).LogFailures(Logger)));

        _open = Signups.IsOpen;
    }

    private async Task ToggleAsync()
    {
        _saving = true;
        try
        {
            await Signups.SetOpenAsync(!Signups.IsOpen);
            _open = Signups.IsOpen;
        }
        finally
        {
            _saving = false;
        }
    }

    public void Dispose() => _subscriptions.Dispose();
}
