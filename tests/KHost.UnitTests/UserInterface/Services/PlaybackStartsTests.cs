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
