using System.Collections.Concurrent;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The host closes a screen it launched by asking it to close its window, so it exits as its
/// close button would and macOS removes the copy of the app it made at launch (#23).</summary>
public class ScreenIpcControllerCloseTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly ScreenIpcController _controller;

    public ScreenIpcControllerCloseTests()
    {
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(true);
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _controller.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private void Receive(IScreenCommand command)
        => _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = command });

    [Fact]
    public async Task CloseWindowCommand_AsksForTheWindowToClose()
    {
        var asked = new TaskCompletionSource();
        _controller.CloseRequested += (_, _) => asked.TrySetResult();

        Receive(new CloseWindowCommand());

        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AnotherCommand_LeavesTheWindowOpen()
    {
        var asked = false;
        _controller.CloseRequested += (_, _) => asked = true;
        var played = new TaskCompletionSource();
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(_ => { played.TrySetResult(); return true; });

        Receive(new PlayCommand());
        await played.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(asked);
    }

    /// <summary>Runs posts on the pool and keeps what an async void handler throws: rethrown
    /// anywhere else, that ends the screen process instead of letting it exit cleanly.</summary>
    private sealed class CatchingContext : SynchronizationContext
    {
        private int _running;
        private int _queued;

        public readonly ConcurrentQueue<Exception> Thrown = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _queued);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try { d(state); }
                catch (Exception ex) { Thrown.Enqueue(ex); }
                finally
                {
                    SetSynchronizationContext(previous);
                    Interlocked.Decrement(ref _queued);
                }
            });
        }

        public override void OperationStarted() => Interlocked.Increment(ref _running);

        public override void OperationCompleted() => Interlocked.Decrement(ref _running);

        /// <summary>Every handler started here has finished, and so has anything it posted.</summary>
        public async Task SettledAsync()
        {
            while (Volatile.Read(ref _running) > 0 || Volatile.Read(ref _queued) > 0)
                await Task.Delay(10);
        }

        public void Run(Action action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { action(); }
            finally { SetSynchronizationContext(previous); }
        }
    }

    [Fact]
    public async Task ACommandStillRunningAsTheScreenCloses_FinishesWithoutThrowing()
    {
        var report = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource();
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(_ => { reached.TrySetResult(); return report.Task; });
        var context = new CatchingContext();

        context.Run(() => Receive(new PlayCommand()));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));                     // inside, waiting on its report
        await _controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); // the window closes meanwhile
        report.TrySetResult(true);

        await context.SettledAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(context.Thrown);
    }

    [Fact]
    public async Task ACommandQueuedBehindOneAsTheScreenCloses_IsDropped()
    {
        var report = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource();
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(_ => { reached.TrySetResult(); return report.Task; });
        var sentToPage = new ConcurrentQueue<string>();
        _player.SendToBrowser = sentToPage.Enqueue;
        var context = new CatchingContext();

        context.Run(() => Receive(new LoadMediaCommand { StreamUrl = "http://h/s.m3u8" }));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        context.Run(() => Receive(new PlayCommand()));                              // waits behind the load
        await _controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        report.TrySetResult(true);

        await context.SettledAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(context.Thrown);
        Assert.DoesNotContain(sentToPage, m => m.Contains("\"type\":\"play\""));    // nothing left to play it on
    }
}
