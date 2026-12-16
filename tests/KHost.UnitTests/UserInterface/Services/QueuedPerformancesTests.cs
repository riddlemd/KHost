using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Services;

/// <summary>The dashboard's panels share one queue read per change: a singer click read the whole
/// queue three times, once per panel.</summary>
public class QueuedPerformancesTests
{
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly QueuedPerformances _queued;

    public QueuedPerformancesTests()
    {
        _performances.ReadQueuedAsync().Returns(_ => new List<Performance> { new() { Id = Guid.NewGuid() } });
        _queued = new QueuedPerformances(_performances, _broker, _time);
    }

    private int Reads() => _performances.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IPerformanceService.ReadQueuedAsync));

    private async Task AskThreeTimesAsync()
    {
        for (var i = 0; i < 3; i++)
            await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ThreePanelsAskingAfterOneChange_ReadTheQueueOnce()
    {
        await _broker.PublishAsync(new SingerQueueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        await AskThreeTimesAsync();

        Assert.Equal(1, Reads());
    }

    public static TheoryData<object> Changes() =>
    [
        new SingerQueueChanged(), new PerformancesChanged(), new ShortPlansChanged(Guid.NewGuid()),
        new MediaLibraryChanged(), new VenuesChanged(), new SelectedVenueChanged(),
    ];

    /// <summary>Each change a panel redraws the queue for reads it again, once.</summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task EachChange_ReadsTheQueueAgain(object change)
    {
        await AskThreeTimesAsync();

        await _broker.PublishAsync(change).WaitAsync(TimeSpan.FromSeconds(5));
        await AskThreeTimesAsync();

        Assert.Equal(2, Reads());
    }

    /// <summary>A panel opened later, with no change between, still reads afresh.</summary>
    [Fact]
    public async Task AReadOlderThanASecond_IsReadAgain()
    {
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
        _time.Advance(QueuedPerformances.MaxAge - TimeSpan.FromMilliseconds(1));
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Reads());

        _time.Advance(TimeSpan.FromMilliseconds(1));
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, Reads());
    }

    [Fact]
    public async Task AFailedRead_IsNotKept()
    {
        _performances.ReadQueuedAsync().Returns(
            _ => Task.FromException<List<Performance>>(new InvalidOperationException("database busy")),
            _ => Task.FromResult(new List<Performance>()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, Reads());
    }

    /// <summary>A change while a read is on its way: those already waiting get that read, the next
    /// panel to ask reads again.</summary>
    [Fact]
    public async Task AChangeDuringARead_TheNextAskReadsAgain()
    {
        var held = new TaskCompletionSource<List<Performance>>();
        _performances.ReadQueuedAsync().Returns(_ => held.Task, _ => Task.FromResult(new List<Performance>()));

        var waiting = _queued.ReadAsync();
        await _broker.PublishAsync(new PerformancesChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        held.SetResult([]);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, Reads());
    }

    /// <summary>Panels filter and sort what they get: each gets its own list.</summary>
    [Fact]
    public async Task EachAsk_GetsItsOwnList()
    {
        var first = await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
        first.Clear();

        var second = await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(second);
    }

    [Fact]
    public async Task Disposed_HearsNoMoreChanges()
    {
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        _queued.Dispose();
        await _broker.PublishAsync(new PerformancesChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        await _queued.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Reads());
    }
}
