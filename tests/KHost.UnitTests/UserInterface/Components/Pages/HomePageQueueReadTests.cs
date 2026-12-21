using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Pages;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Pages;

/// <summary>The whole Hosting Dashboard with a singer selected: a singer click reads the queue once,
/// for the Singer Queue, the selected singer and the search results together.</summary>
public class HomePageQueueReadTests : BunitContext
{
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _bob = new() { Id = Guid.NewGuid(), Name = "Bob" };
    private readonly FakeTimeProvider _clock = new();
    private CountingQueuedPerformances? _asks;

    public HomePageQueueReadTests()
    {
        var media = Substitute.For<IMediaService>();
        media.HasAnyAsync().Returns(true);
        this.AddKHostTestDefaults(broker: _broker, media: media);

        _queue.Users.Returns([_ann, _bob]);
        _queue.SelectedUser.Returns(_ann);
        _queue.SelectedUserId.Returns(_ann.Id);
        _performances.ReadQueuedAsync().Returns(_ => []);

        var venue = new Venue { Id = Guid.NewGuid(), Name = "Bar" };
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(_ => venue);
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(_ => new PaginatedResult<Venue> { Items = [venue] });

        var playback = Substitute.For<IPlaybackService>();
        playback.State.Returns(PlaybackState.Stopped);
        var tips = Substitute.For<ITipsService>();
        tips.GetByUserIdAsync(Arg.Any<Guid>()).Returns(_ => []);

        Services.AddSingleton(_queue);
        Services.AddSingleton(playback);
        Services.AddSingleton(Substitute.For<INextSingerCardService>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(Substitute.For<ICacheService>());
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IAdService>());
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton(tips);
        Services.AddSingleton(_performances);
        Services.AddSingleton(venues);
        Services.AddSingleton<IControlState>(new ControlState());

        // The real shared read, counting how often a panel asks it. Its clock stands still, so the
        // three panels' asks share one read however slowly a loaded machine runs them (on the real
        // clock a gap over QueuedPerformances.MaxAge made a second read and failed the test).
        Services.AddScoped(sp => new QueuedPerformances(
            sp.GetRequiredService<IPerformanceService>(), sp.GetRequiredService<IMessageBroker>(), _clock));
        Services.AddScoped<IQueuedPerformances>(sp => _asks = new CountingQueuedPerformances(sp.GetRequiredService<QueuedPerformances>()));
    }

    private int QueueReads() => _performances.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IPerformanceService.ReadQueuedAsync));

    [Fact]
    public async Task ASingerClick_ReadsTheQueueOnce()
    {
        var page = Render<HomePage>();
        page.WaitForAssertion(() => Assert.True(_asks?.Count >= 3), TimeSpan.FromSeconds(5));
        _performances.ClearReceivedCalls();
        var before = _asks!.Count;

        _queue.SelectedUser.Returns(_bob);
        _queue.SelectedUserId.Returns(_bob.Id);
        await _broker.PublishAsync(new SingerQueueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        // The Singer Queue, the selected singer and the search results each ask...
        page.WaitForAssertion(() => Assert.True(_asks.Count - before >= 3), TimeSpan.FromSeconds(5));
        // ...and one read answers them all.
        Assert.Equal(1, QueueReads());
    }

    private sealed class CountingQueuedPerformances(IQueuedPerformances inner) : IQueuedPerformances
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public Task<List<Performance>> ReadAsync()
        {
            Interlocked.Increment(ref _count);
            return inner.ReadAsync();
        }
    }
}
