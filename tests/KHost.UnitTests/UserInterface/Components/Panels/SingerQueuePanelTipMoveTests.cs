using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Monetary;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>A singer moved up around a tip carries a coin in the row's stats line (no amount; the
/// details are its hover text). Clicking it clears the mark.</summary>
public class SingerQueuePanelTipMoveTests : BunitContext
{
    private const string TipSelector = ".kh-singer-queue-panel__stat--tip";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly ITipMoves _tipMoves = Substitute.For<ITipMoves>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _ben = new() { Id = Guid.NewGuid(), Name = "Ben" };

    public SingerQueuePanelTipMoveTests()
    {
        this.AddKHostTestDefaults(broker: _broker);

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);
        performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(new Dictionary<Guid, int>());

        _queue.Users.Returns(_ => [_ann, _ben]);

        Services.AddSingleton(_queue);
        Services.AddSingleton(venues);
        Services.AddSingleton(performances);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton(_tipMoves);
    }

    private static TipMove ThreeUpFor500 => new(3, 500, new DateTimeOffset(2026, 12, 5, 21, 42, 0, TimeSpan.Zero));

    [Fact]
    public void AMarkedSinger_ShowsACoin_WithNoAmount()
    {
        _tipMoves.For(_ben.Id).Returns(ThreeUpFor500);

        var panel = Render<SingerQueuePanel>();

        var rows = panel.FindAll(".kh-singer-queue-panel__singer-queue__singer");
        Assert.Empty(rows[0].QuerySelectorAll(TipSelector));
        var coin = Assert.Single(rows[1].QuerySelectorAll(TipSelector));
        Assert.NotNull(coin.QuerySelector(".bi-cash-coin"));
        Assert.Equal("", coin.TextContent.Trim());
    }

    [Fact]
    public void TheCoinsHoverText_SaysPlacesTipAndTime_AndHowToClear()
    {
        _tipMoves.For(_ben.Id).Returns(ThreeUpFor500);

        var coin = Render<SingerQueuePanel>().Find(TipSelector);

        var title = coin.GetAttribute("title")!;
        Assert.StartsWith($"Moved up 3 places · {500.CentsToCurrencyString()} tip at ", title);
        Assert.EndsWith(" · click to clear", title);
        Assert.Equal(title, coin.GetAttribute("aria-label"));
    }

    [Fact]
    public void OnePlace_IsSingular()
    {
        _tipMoves.For(_ben.Id).Returns(ThreeUpFor500 with { Places = 1 });

        var title = Render<SingerQueuePanel>().Find(TipSelector).GetAttribute("title")!;

        Assert.StartsWith("Moved up 1 place · ", title);
    }

    [Fact]
    public void ClickingTheCoin_ClearsTheMark_WithoutSelectingTheSinger()
    {
        _tipMoves.For(_ben.Id).Returns(ThreeUpFor500);

        Render<SingerQueuePanel>().Find(TipSelector).Click();

        _tipMoves.Received(1).Clear(_ben.Id);
        _queue.DidNotReceive().SelectUserAsync(Arg.Any<Guid?>());
    }

    [Fact]
    public async Task AMarkArriving_IsDrawnWhenAnnounced()
    {
        var panel = Render<SingerQueuePanel>();
        Assert.Empty(panel.FindAll(TipSelector));

        _tipMoves.For(_ben.Id).Returns(ThreeUpFor500);
        await _broker.PublishAsync(new TipMovesChanged());

        panel.WaitForAssertion(() => Assert.Single(panel.FindAll(TipSelector)));
    }
}
