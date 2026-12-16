using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services;

/// <summary>The console window's one read of the selected venue per change, handed to every panel.</summary>
public class SelectedVenueChangesTests
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    private SelectedVenueChanges Create() => new(_venues, _broker, NullLogger<SelectedVenueChanges>.Instance);

    [Fact]
    public async Task AChange_IsReadOnce_AndHandedToEveryListener()
    {
        var venue = new Venue { Name = "Bar 21" };
        _venues.ReadSelectedVenueAsync().Returns(venue);
        using var changes = Create();
        var heard = new List<Venue?>();
        using var first = changes.Subscribe(heard.Add);
        using var second = changes.Subscribe(heard.Add);

        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        await changes.LastRefresh.WaitAsync(TimeSpan.FromSeconds(5));

        await _venues.Received(1).ReadSelectedVenueAsync();
        Assert.Equal([venue, venue], heard);
    }

    /// <summary>Two changes close together: the first read finishing last must not undo the second.</summary>
    [Fact]
    public async Task AnOlderReadFinishingLast_IsNotHandedOut()
    {
        var older = new TaskCompletionSource<Venue?>();
        var newer = new Venue { Name = "Newer" };
        _venues.ReadSelectedVenueAsync().Returns(older.Task, Task.FromResult<Venue?>(newer));
        using var changes = Create();
        var heard = new List<Venue?>();
        using var listener = changes.Subscribe(heard.Add);

        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        var olderRefresh = changes.LastRefresh;
        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        older.SetResult(new Venue { Name = "Older" });
        await olderRefresh.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([newer], heard);
    }

    [Fact]
    public async Task AListenerThatLeft_HearsNothing_AndOneThatThrows_StopsNoOther()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar 21" });
        using var changes = Create();
        var heard = 0;
        changes.Subscribe(_ => heard += 100).Dispose();
        using var throwing = changes.Subscribe(_ => throw new InvalidOperationException("a panel broke"));
        using var listener = changes.Subscribe(_ => heard++);

        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        await changes.LastRefresh.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, heard);
    }

    [Fact]
    public async Task OnceDisposed_AChangeIsNotRead()
    {
        var changes = Create();
        changes.Dispose();

        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        await _venues.DidNotReceive().ReadSelectedVenueAsync();
    }
}
