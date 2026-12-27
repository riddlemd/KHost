using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.NightLog;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The selected singer's header says how long ago they last sang, beside their song count.</summary>
public class SelectedSingerInfoPanelLastSangTests : BunitContext
{
    private const string Selector = ".kh-selected-singer-info-panel__last-sang";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ISingerLastSang _lastSang = Substitute.For<ISingerLastSang>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 23, 0, 0, TimeSpan.Zero));
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly Venue _bar = new() { Id = Guid.NewGuid(), Name = "Bar 21" };

    public SelectedSingerInfoPanelLastSangTests()
    {
        this.AddKHostTestDefaults(broker: _broker);
        _time.SetLocalTimeZone(TimeZoneInfo.Utc);

        _queue.SelectedUser.Returns(_ann);
        _queue.SelectedUserId.Returns(_ann.Id);
        _performances.ReadQueuedAsync().Returns(_ => []);
        _venues.ReadSelectedVenueAsync().Returns(_ => _bar);
        _venues.ReadAsync(_bar.Id).Returns(_bar);
        _lastSang.ReadAsync(Arg.Any<Guid>()).Returns((LastSang?)null);

        Services.AddSingleton(_queue);
        Services.AddSingleton(_performances);
        Services.AddSingleton(_venues);
        Services.AddSingleton(_playback);
        Services.AddSingleton(Substitute.For<IMediaSearchService>());
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
        Services.AddSingleton(_lastSang);
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddSingleton<IShowNightClock>(new ShowNightClock(_time, _venues));
    }

    private DateTime Ago(TimeSpan ago) => _time.GetUtcNow().UtcDateTime - ago;

    private void Sang(TimeSpan ago, string? song = "Africa", string? artist = "Toto", Guid? venue = null)
        => _lastSang.ReadAsync(_ann.Id).Returns(new LastSang(Ago(ago), song, artist, venue));

    private static string Glyph(AngleSharp.Dom.IElement stat)
        => stat.QuerySelector(".bi")!.ClassList.Single(c => c.StartsWith("bi-"));

    [Fact]
    public void SangTonight_ShowsHowLongAgo_AfterTheSongCount()
    {
        Sang(TimeSpan.FromMinutes(45), venue: _bar.Id);

        var panel = Render<SelectedSingerInfoPanel>();

        var stat = panel.WaitForElement(Selector);
        Assert.Equal("45m ago", stat.TextContent.Trim());
        Assert.Equal("bi-clock-history", Glyph(stat));
        // Tonight is at the venue the host is in: no need to name it.
        Assert.Equal("Last sang 45 minutes ago: Africa (Toto)", stat.GetAttribute("title"));
        Assert.Contains("kh-selected-singer-info-panel__song-count", stat.PreviousElementSibling!.ClassList);
    }

    [Fact]
    public void SangOnAnEarlierNight_NamesTheVenueInTheHoverText()
    {
        Sang(TimeSpan.FromDays(15), song: "Rosanna", venue: _bar.Id);

        var stat = Render<SelectedSingerInfoPanel>().WaitForElement(Selector);

        Assert.Equal("15d ago", stat.TextContent.Trim());
        Assert.Equal("Last sang 15 days ago, at Bar 21: Rosanna (Toto)", stat.GetAttribute("title"));
    }

    [Fact]
    public void NeverSung_SaysFirstTime()
    {
        var stat = Render<SelectedSingerInfoPanel>().WaitForElement(Selector);

        Assert.Equal("First time", stat.TextContent.Trim());
        Assert.Contains("kh-selected-singer-info-panel__last-sang--first", stat.ClassList);
        Assert.Equal("Has not sung with KHost before", stat.GetAttribute("title"));
    }

    [Fact]
    public void OnTheMic_SaysSingingNow()
    {
        Sang(TimeSpan.FromHours(2));
        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ann.Id, MediaId = Guid.NewGuid() });

        var stat = Render<SelectedSingerInfoPanel>().WaitForElement(Selector);

        Assert.Equal("Singing now", stat.TextContent.Trim());
        Assert.Equal("bi-mic-fill", Glyph(stat));
    }

    /// <summary>Nothing announces a minute passing: the header redraws itself.</summary>
    [Fact]
    public void TheTime_KeepsCountingOnItsOwn()
    {
        Sang(TimeSpan.FromMinutes(45));
        var panel = Render<SelectedSingerInfoPanel>();
        panel.WaitForAssertion(() => Assert.Equal("45m ago", panel.Find(Selector).TextContent.Trim()));

        _time.Advance(TimeSpan.FromMinutes(2));

        panel.WaitForAssertion(() => Assert.Equal("47m ago", panel.Find(Selector).TextContent.Trim()));
    }

    /// <summary>Their song ending moves the turn out of the queue: the header reads it again.</summary>
    [Fact]
    public void ASongEnding_IsReadAgain()
    {
        var panel = Render<SelectedSingerInfoPanel>();
        panel.WaitForAssertion(() => Assert.Equal("First time", panel.Find(Selector).TextContent.Trim()));

        Sang(TimeSpan.Zero);
        _broker.Announce(new PerformancesChanged());

        panel.WaitForAssertion(() => Assert.Equal("just now", panel.Find(Selector).TextContent.Trim()));
    }

    /// <summary>A read that fails shows nothing, rather than calling a regular a first-timer.</summary>
    [Fact]
    public void AFailedRead_ShowsNothing()
    {
        _lastSang.ReadAsync(_ann.Id).Returns<LastSang?>(_ => throw new InvalidOperationException("db"));

        var panel = Render<SelectedSingerInfoPanel>();

        panel.WaitForAssertion(() => Assert.Empty(panel.FindAll(Selector)));
    }
}
