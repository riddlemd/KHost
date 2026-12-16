using System.Collections.Concurrent;
using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Pages;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Pages;

/// <summary>A venue change (another venue or host picked, a venue or host's settings saved, the
/// sign-ups lock) is announced to every panel on the dashboard; the panels share one read of the
/// selected venue for it rather than each reading it again.</summary>
public class HomePageVenueReadTests : BunitContext
{
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly Venue _venue = new() { Id = Guid.NewGuid(), Name = "Bar" };
    private readonly ConcurrentQueue<string> _readers = new();

    public HomePageVenueReadTests()
    {
        var media = Substitute.For<IMediaService>();
        media.HasAnyAsync().Returns(true);
        this.AddKHostTestDefaults(broker: _broker, media: media);

        _queue.Users.Returns([_ann]);
        _queue.SelectedUser.Returns(_ann);
        _queue.SelectedUserId.Returns(_ann.Id);
        _venues.ReadSelectedVenueAsync().Returns(_ =>
        {
            _readers.Enqueue(Reader());
            return _venue;
        });
        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(_ => new PaginatedResult<Venue> { Items = [_venue] });

        var playback = Substitute.For<IPlaybackService>();
        playback.State.Returns(PlaybackState.Stopped);
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns(_ => []);
        var tips = Substitute.For<ITipsService>();
        tips.GetByUserIdAsync(Arg.Any<Guid>()).Returns(_ => []);

        Services.AddSingleton(_queue);
        Services.AddSingleton(playback);
        Services.AddSingleton(performances);
        Services.AddSingleton(tips);
        Services.AddSingleton(_venues);
        Services.AddSingleton(Substitute.For<INextSingerCardService>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(Substitute.For<ICacheService>());
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IAdService>());
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton<IControlState>(new ControlState());
    }

    /// <summary>One shared read, plus the singer queue and the selected singer's panels, which read
    /// the venue together with the venue list when any venue changes.</summary>
    [Fact]
    public async Task AVenueChange_IsReadOnceForTheWholeDashboard_ApartFromTheTwoSingerPanels()
    {
        var page = Render<HomePage>();
        page.WaitForElement(".kh-now-playing");
        await SettledAsync();
        _readers.Clear();

        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        // The two that keep their own read are the last to start theirs.
        page.WaitForAssertion(() =>
        {
            Assert.Contains("KHost.UserInterface.Components.Panels.SingerQueuePanel", _readers);
            Assert.Contains("KHost.UserInterface.Components.Panels.SelectedSingerInfoPanel", _readers);
        }, TimeSpan.FromSeconds(5));
        await SettledAsync();

        Assert.True(_readers.Count == 3, $"{_readers.Count} reads: {string.Join(", ", _readers.Order())}");
    }

    /// <summary>The type whose code asked: the first frame in the console's own code.</summary>
    private static string Reader()
        => new System.Diagnostics.StackTrace().GetFrames()
            .Select(frame => frame.GetMethod()?.DeclaringType?.FullName ?? "")
            .Select(name => name.Split('+')[0])
            .FirstOrDefault(name => name.StartsWith("KHost.UserInterface", StringComparison.Ordinal)) ?? "?";

    /// <summary>Until no read has started for 300 ms, at most 5 s: the panels start theirs from
    /// broker handlers, which nothing can await.</summary>
    private async Task SettledAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        var last = -1;
        while (DateTime.UtcNow < deadline && _readers.Count != last)
        {
            last = _readers.Count;
            await Task.Delay(300);
        }
    }
}
