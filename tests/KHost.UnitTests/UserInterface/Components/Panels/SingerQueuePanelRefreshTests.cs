using System.Collections.Concurrent;
using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>A song load announces the queue, the performances and playback together; the counts
/// are read at most twice and the newest answer is the one left on screen.</summary>
public class SingerQueuePanelRefreshTests : BunitContext
{
    private const string RemoveSelector = ".kh-singer-queue-panel__singer-queue__singer__remove-btn";
    private const string QueuedSelector = ".kh-singer-queue-panel__stat--queued";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue _venue = new() { Id = Guid.NewGuid(), Name = "Bar" };
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly FakeTimeProvider _clock = new();

    public SingerQueuePanelRefreshTests()
    {
        this.AddKHostTestDefaults(broker: _broker, dialogs: _dialogs);

        _queue.Users.Returns(_ => [_ann]);
        _performances.ReadQueuedAsync().Returns(_ => [Turn()]);
        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        this.UseAppSettings(new AppSettings { PromptBeforeRemovingSinger = false });
        _venues.ReadSelectedVenueAsync().Returns(_ => _venue);

        Services.AddSingleton(_queue);
        Services.AddSingleton(_venues);
        Services.AddSingleton(_performances);
        Services.AddSingleton(Substitute.For<IPlaybackService>());

        // The shared queue read on a clock the test moves. The defaults' copy keeps a read for a
        // second of real time, so a panel asking again inside that second never reaches
        // ReadQueuedAsync and an extra read could not be seen. Registered after the defaults.
        Services.AddScoped<IQueuedPerformances>(sp => new QueuedPerformances(
            sp.GetRequiredService<IPerformanceService>(), sp.GetRequiredService<IMessageBroker>(), _clock));
    }

    [Fact]
    public async Task ASongLoadsBurst_ReadsTheCountsTwiceNotThrice_AndEndsOnTheNewest()
    {
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("1 song queued", panel.Find(QueuedSelector).GetAttribute("title")));

        var stale = new TaskCompletionSource<List<Performance>>();
        var fresh = new TaskCompletionSource<List<Performance>>();
        var third = new TaskCompletionSource<List<Performance>>();
        _performances.ClearReceivedCalls();
        _performances.ReadQueuedAsync().Returns(stale.Task, fresh.Task, third.Task);

        await _broker.PublishAsync(new SingerQueueChanged());
        await _broker.PublishAsync(new PerformancesChanged());
        await _broker.PublishAsync(new PlaybackChanged());

        await panel.InvokeAsync(() =>
        {
            fresh.SetResult([Turn(), Turn()]);
            third.SetResult([Turn(), Turn()]);
        });
        await panel.InvokeAsync(() => stale.SetResult([Turn()]));

        panel.WaitForAssertion(() => Assert.Equal("2 songs queued", panel.Find(QueuedSelector).GetAttribute("title")));
        Assert.Equal(2, _performances.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IPerformanceService.ReadQueuedAsync)));
    }

    /// <summary>The remove prompt is an App Setting, read at the click: a save applies with no reload.</summary>
    [Fact]
    public async Task TheRemovePromptSavedInAppSettings_AppliesAtTheNextClick_WithoutRereadingTheCounts()
    {
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("1 song queued", panel.Find(QueuedSelector).GetAttribute("title")));
        panel.Find(RemoveSelector).Click();
        await _dialogs.Received(1).ConfirmIfAsync(false, Arg.Any<Func<Task>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>());
        _performances.ClearReceivedCalls();
        // Past the shared read's keep time, so a re-read at the click would reach the service.
        _clock.Advance(QueuedPerformances.MaxAge);

        this.UseAppSettings(new AppSettings { PromptBeforeRemovingSinger = true });
        panel.Find(RemoveSelector).Click();

        await _dialogs.Received(1).ConfirmIfAsync(true, Arg.Any<Func<Task>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>());
        await _performances.DidNotReceive().ReadQueuedAsync();
    }

    [Fact]
    public async Task PlaybackChanged_RereadsNothing()
    {
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("1 song queued", panel.Find(QueuedSelector).GetAttribute("title")));
        _performances.ClearReceivedCalls();
        _venues.ClearReceivedCalls();
        // Past the shared read's keep time, so a re-read on PlaybackChanged would reach the service.
        _clock.Advance(QueuedPerformances.MaxAge);

        await _broker.PublishAsync(new PlaybackChanged());

        await _performances.DidNotReceive().ReadQueuedAsync();
        await _venues.DidNotReceive().ReadSelectedVenueAsync();
    }

    /// <summary>A venue renamed from the menu's flyout, without leaving the dashboard, names the
    /// singers' group in the add box at once.</summary>
    [Fact]
    public async Task AVenueRenamed_NamesTheGroupInTheAddBoxByItsNewName()
    {
        var users = Services.GetRequiredService<IUsersService>();
        users.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>(), Arg.Any<UserSearchOptions?>())
            .Returns(new PaginatedResult<KHostUser> { Items = [_ann], TotalCount = 1 });
        _performances.ReadLastVenueBySingersAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, RecentVenueVisit> { [_ann.Id] = new(_venue.Id, DateTime.UtcNow) });
        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(_ => new PaginatedResult<Venue> { Items = [new Venue { Id = _venue.Id, Name = _venue.Name }], TotalCount = 1 });
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("1 song queued", panel.Find(QueuedSelector).GetAttribute("title")));

        _venue.Name = "The Pub";
        await _broker.PublishAsync(new VenuesChanged());
        panel.Find("input.kh-combobox__input").Input("An");

        panel.WaitForAssertion(() => Assert.Equal("The Pub", panel.Find(".kh-combobox__group").TextContent.Trim()));
    }

    /// <summary>A read failing mid-show leaves the old counts up; the log is where the host's
    /// support finds out why.</summary>
    [Fact]
    public async Task ARefreshThatFails_IsLogged()
    {
        var logger = new RecordingLogger();
        Services.AddSingleton<ILogger<SingerQueuePanel>>(logger);
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("1 song queued", panel.Find(QueuedSelector).GetAttribute("title")));
        var failure = new InvalidOperationException("database is locked");
        _performances.ReadQueuedAsync().Returns(Task.FromException<List<Performance>>(failure));

        await _broker.PublishAsync(new PerformancesChanged());

        panel.WaitForAssertion(() => Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Exception == failure));
    }

    private Performance Turn() => new() { Id = Guid.NewGuid(), SingerId = _ann.Id, MediaId = Guid.NewGuid() };

    private sealed class RecordingLogger : ILogger<SingerQueuePanel>
    {
        public ConcurrentQueue<(LogLevel Level, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, exception));
    }
}
