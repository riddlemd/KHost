using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Monetary;
using KHost.Domain.Services;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Tonight's Tips counts the show night, from the App Settings cut-off, not the calendar day.</summary>
public class SelectedSingerInfoPanelTonightTipsTests : BunitContext
{
    private const string TonightSelector = ".kh-selected-singer-info-panel__tip-figures span[title=\"Tonight's Tips\"]";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly ITipsService _tips = Substitute.For<ITipsService>();
    private readonly FakeTimeProvider _time = new();
    private readonly TestOptionsMonitor<ShowNightClock.ServiceOptions> _night = new(new());
    private readonly KHostUser _singer = new() { Id = Guid.NewGuid(), Name = "Ann" };

    public SelectedSingerInfoPanelTonightTipsTests()
    {
        this.AddKHostTestDefaults();

        // UTC-6 with no summer time: 1:30 am local on Saturday 16 May is 7:30 UTC.
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-6), "Test", "Test"));
        _time.SetUtcNow(new DateTimeOffset(2026, 5, 16, 7, 30, 0, TimeSpan.Zero));

        var venue = new Venue { Id = Guid.NewGuid(), Name = "Bar" };
        venue.Settings.TippingEnabled = true;

        _queue.SelectedUser.Returns(_singer);
        _queue.SelectedUserId.Returns(_singer.Id);
        _performances.ReadQueuedAsync().Returns(_ => []);
        _venues.ReadSelectedVenueAsync().Returns(_ => venue);

        Services.AddSingleton(_queue);
        Services.AddSingleton(_performances);
        Services.AddSingleton(_venues);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton(Substitute.For<IMediaSearchService>());
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton(_tips);
        Services.AddSingleton<IShowNightClock>(new ShowNightClock(_night, _time));
    }

    private Tip TipAt(int day, int hour, int cents)
        => new() { UserId = _singer.Id, AmountInCents = cents, CreatedDate = new DateTime(2026, 5, day, hour, 0, 0, DateTimeKind.Utc) };

    [Fact]
    public void TonightsTips_AfterMidnight_StillCountTheEveningBefore()
    {
        _tips.GetByUserIdAsync(_singer.Id).Returns(
        [
            TipAt(16, 4, 500),  // 10 pm Friday
            TipAt(16, 7, 200),  // 1 am Saturday
            TipAt(15, 4, 900),  // 10 pm Thursday: last night's show
        ]);

        var panel = Render<SelectedSingerInfoPanel>();

        panel.WaitForAssertion(() => Assert.Contains(700.CentsToCurrencyString(), panel.Find(TonightSelector).TextContent));
    }

    [Fact]
    public void TonightsTips_CountFromTheCutOffTheHostSet()
    {
        // Ending the night at midnight puts Friday 10 pm in the night before.
        _night.Set(new() { NightEndsAt = "00:00" });
        _tips.GetByUserIdAsync(_singer.Id).Returns([TipAt(16, 4, 500), TipAt(16, 7, 200)]);

        var panel = Render<SelectedSingerInfoPanel>();

        panel.WaitForAssertion(() => Assert.Contains(200.CentsToCurrencyString(), panel.Find(TonightSelector).TextContent));
    }
}
