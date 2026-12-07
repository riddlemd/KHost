using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.UserInterface.Services;

public sealed class PlaybackStartsTests
{
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly RecordingLogger _logger = new();
    private readonly Performance _performance = new();
    private readonly Media _media = new() { Title = "Song", FilePath = "song.mp4", Status = MediaStatus.Ready };

    public PlaybackStartsTests() => _playback.HasConnectedScreenAsync().Returns(true);

    /// <summary>A second start while the first is still loading (a click again because nothing seemed
    /// to happen while the bed faded, a held Ctrl+Enter) is dropped: starting the same turn twice is
    /// what used to leave the screen holding a stopped song.</summary>
    [Fact]
    public async Task ASecondStartWhileTheFirstIsStillLoading_IsDropped()
    {
        var loading = new TaskCompletionSource();
        _playback.LoadAsync(_performance, _media).Returns(loading.Task);

        var first = _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        var second = _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);

        Assert.True(second.IsCompleted);
        loading.SetResult();
        await Task.WhenAll(first, second);

        await _playback.Received(1).LoadAsync(_performance, _media);
        await _playback.Received(1).PlayAsync();
    }

    /// <summary>Dropped while the screen check is still out too: the guard is taken before the
    /// first await, so two clicks can't both get past it.</summary>
    [Fact]
    public async Task ASecondStartWhileTheFirstAsksForScreens_IsDropped()
    {
        var asking = new TaskCompletionSource<bool>();
        _playback.HasConnectedScreenAsync().Returns(asking.Task);

        var first = _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        var second = _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        asking.SetResult(true);
        await Task.WhenAll(first, second);

        await _playback.Received(1).LoadAsync(_performance, _media);
    }

    [Fact]
    public async Task AStartAfterTheLastFinished_GoesAhead()
    {
        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);

        await _playback.Received(2).LoadAsync(_performance, _media);
        await _playback.Received(2).PlayAsync();
    }

    /// <summary>Each playback service has its own guard: a start on one never blocks another.</summary>
    [Fact]
    public async Task AStartOnAnotherPlayback_IsNotHeldByThisOne()
    {
        var loading = new TaskCompletionSource();
        _playback.LoadAsync(_performance, _media).Returns(loading.Task);
        var other = Substitute.For<IPlaybackService>();
        other.HasConnectedScreenAsync().Returns(true);

        var first = _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        await other.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        loading.SetResult();
        await first;

        await other.Received(1).LoadAsync(_performance, _media);
    }

    [Fact]
    public async Task AStartThatFailed_LeavesTheNextFreeToGo()
    {
        _playback.LoadAsync(_performance, _media).Returns(
            _ => throw new KHostException("Couldn't open it.", "Check the file.", "KH-TEST"),
            _ => Task.CompletedTask);

        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);

        await _playback.Received(2).LoadAsync(_performance, _media);
        await _playback.Received(1).PlayAsync();
    }

    [Fact]
    public async Task AStartThatThrewSomethingElse_LeavesTheNextFreeToGo()
    {
        _playback.LoadAsync(_performance, _media).Returns(
            _ => throw new IOException("disk gone"),
            _ => Task.CompletedTask);

        await Assert.ThrowsAsync<IOException>(() => _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger));
        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);

        await _playback.Received(1).PlayAsync();
    }

    /// <summary>The no-screens prompt is shown with the guard already let go, so the host can start
    /// again as soon as a screen is up.</summary>
    [Fact]
    public async Task AStartRefusedForNoScreens_LeavesTheNextFreeToGo()
    {
        _playback.HasConnectedScreenAsync().Returns(false, true);

        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);
        await _playback.LoadAndPlayAsync(_dialogs, _performance, _media, () => Task.CompletedTask, _logger);

        await _dialogs.Received(1).ShowNoScreensAsync();
        await _playback.Received(1).LoadAsync(_performance, _media);
    }

    /// <summary>Retry pressed while the error dialog is still up starts again: the guard is let go
    /// before the dialog opens, not when it closes.</summary>
    [Fact]
    public async Task RetryPressedWhileTheErrorIsShowing_StartsAgain()
    {
        _playback.LoadAsync(_performance, _media).Returns(
            _ => throw new KHostException("Couldn't open it.", "Check the file.", "KH-TEST"),
            _ => Task.CompletedTask);

        Func<Task> retry = null!;
        retry = () => _playback.LoadAndPlayAsync(_dialogs, _performance, _media, retry, _logger);
        _dialogs.ShowErrorAsync(Arg.Any<KHostException>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(call => { call.ArgAt<Action?>(2)!(); return Task.CompletedTask; });

        await retry();

        await _playback.Received(2).LoadAsync(_performance, _media);
        await _playback.Received(1).PlayAsync();
    }

    /// <summary>The error dialog's Retry runs the start again with nothing awaiting it, so a failure that is
    /// not a KHostException (a disk error, a database error) would otherwise reach nobody.</summary>
    [Fact]
    public async Task ARetryThatFailsWithAPlainException_IsLogged()
    {
        _playback.LoadAsync(_performance, _media).Returns(
            _ => throw new KHostException("Couldn't open it.", "Check the file.", "KH-TEST"),
            _ => throw new IOException("disk gone"));
        Action? onRetry = null;
        _dialogs.ShowErrorAsync(Arg.Any<KHostException>(), Arg.Any<string>(), Arg.Do<Action?>(a => onRetry = a), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        Func<Task> retry = null!;
        retry = () => _playback.LoadAndPlayAsync(_dialogs, _performance, _media, retry, _logger);

        await retry();
        onRetry!();

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<IOException>(entry.Exception);
        await _dialogs.Received(1).ShowErrorAsync(Arg.Any<KHostException>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task ARetryThatWorks_LogsNothing()
    {
        _playback.LoadAsync(_performance, _media).Returns(
            _ => throw new KHostException("Couldn't open it.", "Check the file.", "KH-TEST"),
            _ => Task.CompletedTask);
        Action? onRetry = null;
        _dialogs.ShowErrorAsync(Arg.Any<KHostException>(), Arg.Any<string>(), Arg.Do<Action?>(a => onRetry = a), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        Func<Task> retry = null!;
        retry = () => _playback.LoadAndPlayAsync(_dialogs, _performance, _media, retry, _logger);

        await retry();
        onRetry!();

        await _playback.Received(1).PlayAsync();
        Assert.Empty(_logger.Entries);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, exception));
    }
}
