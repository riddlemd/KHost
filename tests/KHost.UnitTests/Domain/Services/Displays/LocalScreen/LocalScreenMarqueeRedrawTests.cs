using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>The marquee follows the queue after the screen joined, not only at the join.</summary>
/// <remarks>Real broker, real up-next list and real provider, so the path under test is the one a
/// queue edit takes in the app: the producer's message, the up-next announcement, the redraw.</remarks>
public class LocalScreenMarqueeRedrawTests : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(50);

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly UpNextService _upNext;
    private readonly LocalScreenDisplayProvider _provider;
    private readonly Venue.VenueSettings _settings = new() { MarqueeEnabled = true, MarqueeSingerCount = 3 };

    private volatile List<KHostUser> _singers = [Singer("Ada"), Singer("Bo")];
    private volatile List<Performance> _queued = [];

    public LocalScreenMarqueeRedrawTests()
    {
        _queue.Users.Returns(_ => _singers);
        _performances.ReadQueuedAsync().Returns(_ => _queued);
        _venues.ReadSelectedVenueAsync().Returns(_ => new Venue { Name = "The Bar", Settings = _settings });

        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<IPlaybackService>());
        services.AddSingleton<IUpNextService>(_ => _upNext!);
        services.AddSingleton(_queue);
        services.AddSingleton(_performances);
        var provider = services.BuildServiceProvider();

        _upNext = new UpNextService(
            NullLogger<UpNextService>.Instance, _broker, _venues, _queue, _performances, _media, provider, _time, Settle);

        _provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], _broker, _venues,
            services: provider, redrawSettle: Settle, time: _time);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _upNext.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task SingerQueueChanged_AfterTheScreenJoined_ResendsTheMarqueeWithTheNewSingers()
    {
        await JoinAsync();

        _singers = [Singer("Ada"), Singer("Bo"), Singer("Cy")];
        _broker.Announce(new SingerQueueChanged());

        Assert.True(await _time.AdvanceUntilAsync(Settle, () => Sent().Any(m => Named(m) == "Ada, Bo, Cy")));
    }

    [Fact]
    public async Task SingerQueueChanged_WithTheListUnchanged_SendsNoSecondMarquee()
    {
        await JoinAsync();

        _broker.Announce(new SingerQueueChanged());
        _time.Advance(Settle, steps: 8);

        Assert.Empty(Sent());
    }

    /// <summary>The message counts the whole queue: a singer joining past the names the band shows
    /// moves no one in it, and the count still follows (through who-is-next's own announcement).</summary>
    [Fact]
    public async Task SingerQueueChanged_ASingerJoiningPastTheNamesShown_StillCountsThem()
    {
        _settings.MarqueeSingerCount = 1;
        _settings.MarqueeMessage = "{singers-count} singing";
        await JoinAsync("Ada");

        _singers = [.. _singers, Singer("Cy")];
        _broker.Announce(new SingerQueueChanged());

        Assert.True(await _time.AdvanceUntilAsync(Settle, () => Sent().Any(m => m.Message == "3 singing")));
    }

    /// <summary>A song added behind someone's next moves no one in the band; the song count still follows.</summary>
    [Fact]
    public async Task PerformancesChanged_ASongAddedBehindTheNext_StillCountsIt()
    {
        _settings.MarqueeSingerCount = 1;
        _settings.MarqueeMessage = "{songs-count} songs";
        await JoinAsync("Ada");

        _queued = [new Performance { SingerId = _singers[1].Id, MediaId = Guid.NewGuid() }];
        _broker.Announce(new PerformancesChanged());

        Assert.True(await _time.AdvanceUntilAsync(Settle, () => Sent().Any(m => m.Message == "1 songs")));
    }

    /// <summary>Joins a screen and waits out the full draw a join sends, then forgets it.</summary>
    private async Task JoinAsync(string named = "Ada, Bo")
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns(LocalScreenDisplayProvider.LocalScreenId);
        connection.ConnectionId.Returns("conn-a");

        _screenServer.ScreenConnected += Raise.EventWith(
            _screenServer, new ScreenConnectionEventArgs { Connection = connection });

        Assert.True(await _time.AdvanceUntilAsync(Settle, () => Sent().Any(m => Named(m) == named)));
        _time.Advance(Settle, steps: 4);
        _screenServer.ClearReceivedCalls();
    }

    private static KHostUser Singer(string name) => new() { Id = Guid.NewGuid(), Name = name };

    // Names only: these tests never queue a song, so each turn is one plain Singer segment and the
    // real divider (a "•", not ", ") never enters into what this compares.
    private static string Named(MarqueeContent marquee)
        => string.Join(", ", marquee.Entries.Where(s => s.Kind != MarqueeSegmentKind.Separator).Select(s => s.Text));

    /// <summary>Every marquee the screen was sent, as drawn.</summary>
    private List<MarqueeContent> Sent()
        => [.. _screenServer.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
            .Select(call => call.GetArguments()[0])
            .OfType<SetScreenComponentCommand>()
            .Where(command => command.Item == ScreenItem.Marquee)
            .Select(command => command.Content)
            .OfType<MarqueeContent>()];
}
