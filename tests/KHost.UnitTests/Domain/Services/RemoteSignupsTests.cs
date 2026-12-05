using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The queue's lock on remote sign-ups: the console's own state for tonight, not a venue
/// setting, so every launch starts open.</summary>
public class RemoteSignupsTests
{
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    private RemoteSignups Signups() => new(_broker, NullLogger<RemoteSignups>.Instance);

    [Fact]
    public void EveryLaunch_StartsOpen()
        => Assert.True(Signups().IsOpen);

    /// <summary>Announced as the selected venue changing, because that is what everything that
    /// shows or enforces sign-ups (the QR code, the KaraFun plugin's remote) already listens to.</summary>
    [Fact]
    public async Task Closing_ClosesThem_AndAnnouncesIt()
    {
        var signups = Signups();
        var heard = 0;
        using var _ = _broker.Subscribe<SelectedVenueChanged>(_ => heard++);

        await signups.SetOpenAsync(false);

        Assert.False(signups.IsOpen);
        Assert.Equal(1, heard);
    }

    [Fact]
    public async Task SettingWhatItAlreadyIs_AnnouncesNothing()
    {
        var signups = Signups();
        var heard = 0;
        using var _ = _broker.Subscribe<SelectedVenueChanged>(_ => heard++);

        await signups.SetOpenAsync(true);

        Assert.Equal(0, heard);
    }
}
