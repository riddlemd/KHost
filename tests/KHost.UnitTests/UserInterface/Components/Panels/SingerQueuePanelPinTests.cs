using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The pin button on each queue row, before ↑ ↓ ×: a pinned singer stays in the queue with
/// no songs, whatever the venue's "remove singers with no songs after".</summary>
public class SingerQueuePanelPinTests : BunitContext
{
    private const string PinSelector = ".kh-singer-queue-panel__singer-queue__singer__pin-btn";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _ben = new() { Id = Guid.NewGuid(), Name = "Ben" };
    private readonly PinnedSingers _pins;

    public SingerQueuePanelPinTests()
    {
        this.AddKHostTestDefaults(broker: _broker);

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);
        performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(new Dictionary<Guid, int>());

        _queue.Users.Returns(_ => [_ann, _ben]);
        _pins = new PinnedSingers(_broker, _queue);

        Services.AddSingleton(_queue);
        Services.AddSingleton(venues);
        Services.AddSingleton(performances);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton<IPinnedSingers>(_pins);
    }

    private static string Glyph(AngleSharp.Dom.IElement button)
        => button.QuerySelector(".bi")!.ClassList.Single(c => c.StartsWith("bi-"));

    [Fact]
    public void EveryRow_HasAPinButtonBeforeTheMoveButtons_Unpinned()
    {
        var rows = Render<SingerQueuePanel>().FindAll(".kh-singer-queue-panel__singer-queue__singer");

        Assert.All(rows, row =>
        {
            var actions = row.QuerySelector(".kh-singer-queue-panel__singer-queue__singer__actions")!.Children;
            Assert.Contains("kh-singer-queue-panel__singer-queue__singer__pin-btn", actions[0].ClassList);
            Assert.Equal("bi-pin-angle", Glyph(actions[0]));
            Assert.Equal("false", actions[0].GetAttribute("aria-pressed"));
            Assert.Equal("Pin: keep in the queue if they run out of songs", actions[0].GetAttribute("title"));
        });
    }

    [Fact]
    public void Clicking_PinsThatSinger_AndTheButtonFillsIn()
    {
        var panel = Render<SingerQueuePanel>();

        panel.FindAll(PinSelector)[1].Click();

        Assert.True(_pins.IsPinned(_ben.Id));
        Assert.False(_pins.IsPinned(_ann.Id));
        panel.WaitForAssertion(() =>
        {
            var pin = panel.FindAll(PinSelector)[1];
            Assert.Equal("bi-pin-angle-fill", Glyph(pin));
            Assert.Contains("kh-singer-queue-panel__singer-queue__singer__pin-btn--pinned", pin.ClassList);
            Assert.Equal("true", pin.GetAttribute("aria-pressed"));
            Assert.Equal("Pinned: stays in the queue with no songs · click to unpin", pin.GetAttribute("title"));
        });
    }

    [Fact]
    public void ClickingAgain_Unpins()
    {
        _pins.Toggle(_ben.Id);
        var panel = Render<SingerQueuePanel>();

        panel.FindAll(PinSelector)[1].Click();

        Assert.False(_pins.IsPinned(_ben.Id));
        panel.WaitForAssertion(() => Assert.Equal("bi-pin-angle", Glyph(panel.FindAll(PinSelector)[1])));
    }

    /// <summary>Like ↑ ↓ ×, the button acts on its row without selecting it: its click stops at the
    /// button rather than reaching the row's own (bUnit does not bubble, so the marker is checked).</summary>
    [Fact]
    public void Clicking_DoesNotReachTheRow()
    {
        var pin = Render<SingerQueuePanel>().FindAll(PinSelector)[1];

        Assert.True(pin.HasAttribute("blazor:onclick:stoppropagation"));
    }

    /// <summary>Pinned on another console, or the pin taken off as they left: this one follows.</summary>
    [Fact]
    public void APinChangedElsewhere_IsShown()
    {
        var panel = Render<SingerQueuePanel>();

        _pins.Toggle(_ann.Id);

        panel.WaitForAssertion(() => Assert.Equal("bi-pin-angle-fill", Glyph(panel.FindAll(PinSelector)[0])));
    }
}
