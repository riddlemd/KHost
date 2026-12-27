using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The hourglass on a queue row: how long a singer with no songs has before the venue's rule
/// takes them out of the queue. Shown only while removal is on and the venue shows it.</summary>
public class SingerQueuePanelIdleCountdownTests : BunitContext
{
    private const string CountdownSelector = ".kh-singer-queue-panel__stat--leaves";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IIdleSingerCountdown _countdown = Substitute.For<IIdleSingerCountdown>();
    private readonly FakeTimeProvider _time = new();
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _ben = new() { Id = Guid.NewGuid(), Name = "Ben" };
    private Venue? _venue = new() { Name = "Bar 21", Settings = new() { RemoveIdleSingersAfterMinutes = 10 } };

    public SingerQueuePanelIdleCountdownTests()
    {
        this.AddKHostTestDefaults(broker: _broker);

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns(_ => Task.FromResult<Venue?>(_venue));
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);
        performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(new Dictionary<Guid, int>());

        _queue.Users.Returns(_ => [_ann, _ben]);
        _countdown.TimeLeft(Arg.Any<Guid>()).Returns((TimeSpan?)null);

        Services.AddSingleton(_queue);
        Services.AddSingleton(venues);
        Services.AddSingleton(performances);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton(_countdown);
        Services.AddSingleton<TimeProvider>(_time);
    }

    private void Left(KHostUser singer, TimeSpan? left) => _countdown.TimeLeft(singer.Id).Returns(left);

    private static AngleSharp.Dom.IElement? CountdownOf(IRenderedComponent<SingerQueuePanel> panel, string name)
        => panel.FindAll(".kh-singer-queue-panel__singer-queue__singer")
            .Single(row => row.QuerySelector(".kh-singer-queue-panel__singer-queue__singer__name")!.TextContent == name)
            .QuerySelector(CountdownSelector);

    [Fact]
    public void ASingerCountingDown_ShowsTheMinutesLeft_WithItsHoverText()
    {
        Left(_ann, TimeSpan.FromMinutes(4));

        var panel = Render<SingerQueuePanel>();

        var stat = CountdownOf(panel, "Ann")!;
        Assert.Equal("4m", stat.TextContent.Trim());
        Assert.Equal("Leaves the queue in about 4 minutes unless they queue a song. Pin them to keep them.", stat.GetAttribute("title"));
        Assert.Equal("bi-hourglass-split", stat.QuerySelector(".bi")!.ClassList.Single(c => c.StartsWith("bi-")));
        Assert.DoesNotContain("kh-singer-queue-panel__stat--leaves-soon", stat.ClassList);
    }

    [Fact]
    public void TheLastTwoMinutes_TurnRed_AndTheLastSaysUnderAMinute()
    {
        Left(_ann, TimeSpan.FromSeconds(90));
        Left(_ben, TimeSpan.FromSeconds(20));

        var panel = Render<SingerQueuePanel>();

        Assert.Contains("kh-singer-queue-panel__stat--leaves-soon", CountdownOf(panel, "Ann")!.ClassList);
        Assert.Equal("<1m", CountdownOf(panel, "Ben")!.TextContent.Trim());
    }

    [Fact]
    public void ASingerNotCounting_HasNoHourglass()
    {
        Left(_ann, TimeSpan.FromMinutes(4));

        var panel = Render<SingerQueuePanel>();

        Assert.Null(CountdownOf(panel, "Ben"));
    }

    /// <summary>A pin stops the clock, but the remover only sees it on its next check: the row drops
    /// the hourglass at once rather than up to 10 s later.</summary>
    [Fact]
    public void APinnedSinger_HasNoHourglass_EvenBeforeTheNextCheck()
    {
        var pins = Substitute.For<IPinnedSingers>();
        pins.IsPinned(_ann.Id).Returns(true);
        Services.AddSingleton(pins);
        Left(_ann, TimeSpan.FromMinutes(4));

        Assert.Null(CountdownOf(Render<SingerQueuePanel>(), "Ann"));
    }

    [Fact]
    public void AVenueThatHidesIt_ShowsNoHourglass()
    {
        _venue!.Settings.ShowIdleSingerCountdown = false;
        Left(_ann, TimeSpan.FromMinutes(4));

        Assert.Empty(Render<SingerQueuePanel>().FindAll(CountdownSelector));
    }

    [Fact]
    public void WithRemovalOff_ThereIsNoHourglass()
    {
        _venue!.Settings.RemoveIdleSingersAfterMinutes = 0;
        Left(_ann, TimeSpan.FromMinutes(4));

        Assert.Empty(Render<SingerQueuePanel>().FindAll(CountdownSelector));
    }

    [Fact]
    public void ACountStarting_IsShownAtOnce()
    {
        var panel = Render<SingerQueuePanel>();
        Assert.Empty(panel.FindAll(CountdownSelector));

        Left(_ann, TimeSpan.FromMinutes(10));
        _broker.Announce(new IdleCountdownsChanged());

        panel.WaitForAssertion(() => Assert.Equal("10m", CountdownOf(panel, "Ann")!.TextContent.Trim()));
    }

    /// <summary>Nothing announces a minute passing: the panel redraws itself while removal is on.</summary>
    [Fact]
    public void TheMinutes_TickDownOnTheirOwn()
    {
        Left(_ann, TimeSpan.FromMinutes(4));
        var panel = Render<SingerQueuePanel>();

        Left(_ann, TimeSpan.FromMinutes(3));
        _time.Advance(TimeSpan.FromSeconds(10));

        panel.WaitForAssertion(() => Assert.Equal("3m", CountdownOf(panel, "Ann")!.TextContent.Trim()));
    }
}
