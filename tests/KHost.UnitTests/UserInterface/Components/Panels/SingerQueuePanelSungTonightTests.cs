using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Each singer's row counts the songs they have sung tonight, from the show night's start.</summary>
public class SingerQueuePanelSungTonightTests : BunitContext
{
    private const string SungSelector = ".kh-singer-queue-panel__stat--sung";

    private static readonly DateTime TonightStarted = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _bob = new() { Id = Guid.NewGuid(), Name = "Bob" };

    public SingerQueuePanelSungTonightTests()
    {
        this.AddKHostTestDefaults();

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        var clock = Substitute.For<IShowNightClock>();
        clock.TonightStartedAtUtc().Returns(TonightStarted);

        _queue.Users.Returns(_ => [_ann, _bob]);
        _performances.ReadQueuedAsync().Returns([]);
        _performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), TonightStarted)
            .Returns(new Dictionary<Guid, int> { [_ann.Id] = 3 });

        Services.AddSingleton(_queue);
        Services.AddSingleton(venues);
        Services.AddSingleton(_performances);
        Services.AddSingleton(clock);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
    }

    [Fact]
    public void EachRow_ShowsTheSongsSungSinceTonightBegan()
    {
        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() =>
        {
            var sung = panel.FindAll(SungSelector);
            Assert.Equal("3", sung[0].TextContent.Trim());
            Assert.Equal("3 sung tonight", sung[0].GetAttribute("title"));
            // Nobody counted is a singer who has not sung yet tonight.
            Assert.Equal("0", sung[1].TextContent.Trim());
            Assert.Equal("0 sung tonight", sung[1].GetAttribute("title"));
        });
    }

    [Fact]
    public void TheCount_AsksForTheQueuedSingersOnly()
    {
        Render<SingerQueuePanel>();

        _performances.Received().CountSungSinceAsync(
            Arg.Is<IEnumerable<Guid>>(ids => ids.OrderBy(i => i).SequenceEqual(new[] { _ann.Id, _bob.Id }.OrderBy(i => i))),
            TonightStarted);
    }
}
