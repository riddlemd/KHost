using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace KHost.UnitTests.UserInterface.Startup;

public class ConsoleCloseGuardTests
{
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly CloseIntent _intent = new();
    private CloseChoice _nativeAnswer = CloseChoice.None;
    private int _nativeAsked;
    private int _closes;

    private Func<Task> _onClose = () => Task.CompletedTask;
    private Func<Task> _onRestart = () => Task.CompletedTask;
    private Action? _onCancel;
    private int _singers = -1, _songs = -1;

    public ConsoleCloseGuardTests()
    {
        _dialogs.HasConsole.Returns(true);
        _queue.Users.Returns([new KHostUser { Name = "A" }, new KHostUser { Name = "B" }]);
        _performances.ReadQueuedAsync().Returns([new Performance(), new Performance(), new Performance()]);
        _dialogs.ShowCloseKHostAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask)
            .AndDoes(call =>
            {
                _singers = call.ArgAt<int>(0);
                _songs = call.ArgAt<int>(1);
                _onClose = call.ArgAt<Func<Task>>(2);
                _onRestart = call.ArgAt<Func<Task>>(3);
                _onCancel = call.ArgAt<Action?>(4);
            });
    }

    private ConsoleCloseGuard Guard() => new(_dialogs, _queue, _performances, _intent,
        () => { _nativeAsked++; return Task.FromResult(_nativeAnswer); }, NullLogger.Instance);

    private async Task<bool> CloseOnce(ConsoleCloseGuard guard)
    {
        var allowed = guard.OnClosing(() => _closes++);
        await guard.Asking;
        return allowed;
    }

    [Fact]
    public async Task FirstClose_IsHeldAndAsksWithTheQueueCounts()
    {
        var guard = Guard();

        Assert.False(await CloseOnce(guard));
        Assert.Equal(2, _singers);
        Assert.Equal(3, _songs);
        Assert.Equal(0, _closes);
        Assert.Equal(CloseChoice.None, _intent.Choice);
    }

    [Fact]
    public async Task Close_RecordsCloseAndClosesTheWindow_ThenLetsTheCloseThrough()
    {
        var guard = Guard();
        await CloseOnce(guard);

        await _onClose();

        Assert.Equal(CloseChoice.Close, _intent.Choice);
        Assert.Equal(1, _closes);
        Assert.True(guard.OnClosing(() => _closes++));
    }

    [Fact]
    public async Task Restart_RecordsRestart_SoTheQueueIsKept()
    {
        var guard = Guard();
        await CloseOnce(guard);

        await _onRestart();

        Assert.Equal(CloseChoice.Restart, _intent.Choice);
        Assert.Equal(1, _closes);
    }

    [Fact]
    public async Task Cancel_KeepsTheWindowOpen_AndTheNextCloseAsksAgain()
    {
        var guard = Guard();
        await CloseOnce(guard);

        _onCancel!();
        Assert.Equal(0, _closes);
        Assert.Equal(CloseChoice.None, _intent.Choice);

        Assert.False(await CloseOnce(guard));
        await _dialogs.Received(2).ShowCloseKHostAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task ASecondCloseWhileAsking_DoesNotOpenAnotherDialog()
    {
        var guard = Guard();
        await CloseOnce(guard);

        Assert.False(await CloseOnce(guard));

        await _dialogs.Received(1).ShowCloseKHostAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task Approved_LetsAHostStopThroughWithoutAsking()
    {
        var guard = Guard();
        guard.Approve();

        Assert.True(guard.OnClosing(() => _closes++));
        await _dialogs.DidNotReceive().ShowCloseKHostAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<Action?>());
        Assert.Equal(CloseChoice.None, _intent.Choice);
    }

    [Theory]
    [InlineData(CloseChoice.Close, 1)]
    [InlineData(CloseChoice.Restart, 1)]
    [InlineData(CloseChoice.None, 0)]
    public async Task WithNoConsolePage_AsksTheNativeBoxInstead(CloseChoice answer, int closes)
    {
        _dialogs.HasConsole.Returns(false);
        _nativeAnswer = answer;
        var guard = Guard();

        Assert.False(await CloseOnce(guard));

        Assert.Equal(1, _nativeAsked);
        Assert.Equal(answer, _intent.Choice);
        Assert.Equal(closes, _closes);
        await _dialogs.DidNotReceive().ShowCloseKHostAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task CountsThatCannotBeRead_StillAsk()
    {
        _performances.ReadQueuedAsync().Returns<Task<List<Performance>>>(_ => throw new InvalidOperationException("db"));
        var guard = Guard();

        Assert.False(await CloseOnce(guard));

        Assert.Equal(2, _singers);
        Assert.Equal(0, _songs);
    }
}
