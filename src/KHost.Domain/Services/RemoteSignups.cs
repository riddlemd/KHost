using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>Whether guests may sign up for songs from their phones: the lock in the singer queue's
/// header. The console's own state for tonight, not a venue setting, so every launch starts open.</summary>
public interface IRemoteSignups
{
    bool IsOpen { get; }

    Task SetOpenAsync(bool open);
}

/// <inheritdoc />
/// <remarks>A change is announced as <see cref="SelectedVenueChanged"/>: it is what everything that
/// shows or enforces sign-ups already listens to (the screen's QR code, the KaraFun plugin's remote,
/// which reads the answer from <c>Venue.VenueSettings.AllowGuestRemote</c> on the selected venue).</remarks>
public sealed class RemoteSignups(IMessageBroker broker, ILogger<RemoteSignups> logger, INightLog? nightLog = null) : IRemoteSignups
{
    private volatile bool _open = true;

    public bool IsOpen => _open;

    public async Task SetOpenAsync(bool open)
    {
        if (_open == open) return;

        _open = open;
        logger.LogInformation("Remote sign-ups {State}", open ? "opened" : "closed");
        nightLog?.Record(new NightEvent { Kind = open ? NightEventKind.SignupsOpened : NightEventKind.SignupsLocked });

        await broker.PublishAsync(new SelectedVenueChanged());
    }
}
