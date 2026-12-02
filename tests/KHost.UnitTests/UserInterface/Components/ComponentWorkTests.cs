using System.Collections.Concurrent;
using KHost.UserInterface.Components;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.UserInterface.Components;

public class ComponentWorkTests
{
    private readonly RecordingLogger _logger = new();

    [Fact]
    public async Task LogFailures_LogsWorkThatFails()
    {
        var failure = new InvalidOperationException("database is locked");
        var work = new TaskCompletionSource();

        work.Task.LogFailures(_logger);
        work.SetException(failure);

        await WaitForAsync(() => !_logger.Entries.IsEmpty);
        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(failure, entry.Exception);
    }

    [Fact]
    public async Task LogFailures_LogsNothing_ForWorkThatSucceedsOrIsCancelled()
    {
        Task.CompletedTask.LogFailures(_logger);
        Task.FromCanceled(new CancellationToken(canceled: true)).LogFailures(_logger);
        await Task.Delay(50);

        Assert.Empty(_logger.Entries);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
    }

    private sealed class RecordingLogger : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, exception));
    }
}
