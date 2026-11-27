using KHost.Abstractions.Models;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Displays;

/// <summary>The unsaved layout a host is previewing on the screen.</summary>
public class ScreenLayoutDraftServiceTests
{
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    [Fact]
    public async Task ShowAsync_KeepsACopyAndAnnounces()
    {
        var service = new ScreenLayoutDraftService(_broker);
        var announced = 0;
        using var _ = _broker.Subscribe<ScreenLayoutDraftChanged>(_ => announced++);
        var venueId = Guid.NewGuid();
        var layout = new ScreenLayout { Items = [new() { Item = ScreenItem.UpNext, Slot = ScreenSlot.Bottom }] };

        await service.ShowAsync(venueId, layout);
        layout.Items[0].Slot = ScreenSlot.Top;

        Assert.Equal(venueId, service.VenueId);
        Assert.Equal(ScreenSlot.Bottom, service.Draft!.Items[0].Slot);
        Assert.Equal(1, announced);
    }

    [Fact]
    public async Task ClearAsync_PutsTheSavedLayoutBack_AndIsQuietWithNothingUp()
    {
        var service = new ScreenLayoutDraftService(_broker);
        var announced = 0;
        using var _ = _broker.Subscribe<ScreenLayoutDraftChanged>(_ => announced++);

        await service.ClearAsync();
        Assert.Equal(0, announced);

        await service.ShowAsync(Guid.NewGuid(), new ScreenLayout());
        await service.ClearAsync();

        Assert.Null(service.Draft);
        Assert.Null(service.VenueId);
        Assert.Equal(2, announced);
    }
}
