using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>A pinned singer stays in the queue with no songs. The pin lasts until the host unpins
/// them or they leave the queue (by hand, or as the show closes); it is never saved, so KHost
/// closing takes every pin with it.</summary>
public class PinnedSingersTests : IDisposable
{
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly List<KHostUser> _waiting = [];
    private readonly PinnedSingers _pins;
    private int _announced;

    public PinnedSingersTests()
    {
        _queue.Users.Returns(_ => _waiting.ToList());
        _pins = new PinnedSingers(_broker, _queue);
        _broker.Subscribe<SingerPinsChanged>(_ => Interlocked.Increment(ref _announced));
    }

    public void Dispose() => _pins.Dispose();

    private KHostUser Waiting(string name)
    {
        var user = new KHostUser { Id = Guid.NewGuid(), Name = name };
        _waiting.Add(user);
        return user;
    }

    [Fact]
    public void NobodyIsPinned_UntilTheHostPinsThem()
    {
        var ada = Waiting("Ada");

        Assert.False(_pins.IsPinned(ada.Id));
    }

    [Fact]
    public void Toggle_PinsThenUnpins_AndSaysSoEachTime()
    {
        var ada = Waiting("Ada");

        _pins.Toggle(ada.Id);
        Assert.True(_pins.IsPinned(ada.Id));
        Assert.Equal(1, Volatile.Read(ref _announced));

        _pins.Toggle(ada.Id);
        Assert.False(_pins.IsPinned(ada.Id));
        Assert.Equal(2, Volatile.Read(ref _announced));
    }

    [Fact]
    public void APinIsTheSingersOwn()
    {
        var ada = Waiting("Ada");
        var ben = Waiting("Ben");

        _pins.Toggle(ada.Id);

        Assert.False(_pins.IsPinned(ben.Id));
    }

    /// <summary>Removed by hand, or the queue cleared as the show closes: back as a new arrival, unpinned.</summary>
    [Fact]
    public async Task LeavingTheQueue_TakesThePinOff()
    {
        var ada = Waiting("Ada");
        var ben = Waiting("Ben");
        _pins.Toggle(ada.Id);
        _pins.Toggle(ben.Id);

        _waiting.Remove(ada);
        await _broker.PublishAsync(new SingerQueueChanged());

        Assert.False(_pins.IsPinned(ada.Id));
        Assert.True(_pins.IsPinned(ben.Id));

        _waiting.Add(ada);
        await _broker.PublishAsync(new SingerQueueChanged());
        Assert.False(_pins.IsPinned(ada.Id));
    }

    [Fact]
    public async Task AQueueChangeThatTakesNoPinOff_SaysNothing()
    {
        var ada = Waiting("Ada");
        _pins.Toggle(ada.Id);
        var before = Volatile.Read(ref _announced);

        Waiting("Ben");
        await _broker.PublishAsync(new SingerQueueChanged());

        Assert.Equal(before, Volatile.Read(ref _announced));
    }
}
