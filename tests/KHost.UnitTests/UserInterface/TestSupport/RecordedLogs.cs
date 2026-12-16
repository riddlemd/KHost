using System.Collections.Concurrent;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.UserInterface;

/// <summary>One line a component logged, with what it was logged for.</summary>
internal sealed record RecordedLog(string Category, LogLevel Level, string Message, Exception? Exception);

/// <summary>Every warning and error the components of one fixture log, for a test that checks a
/// failure reaches the log.</summary>
internal sealed class RecordedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<RecordedLog> _entries = new();

    public IReadOnlyList<RecordedLog> Entries => [.. _entries];

    /// <summary>The warnings and errors logged with <paramref name="exception"/> as their cause.</summary>
    public IReadOnlyList<RecordedLog> For(Exception exception) => [.. _entries.Where(entry => ReferenceEquals(entry.Exception, exception))];

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private sealed class Logger(RecordedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                owner._entries.Enqueue(new RecordedLog(category, logLevel, formatter(state, exception), exception));
        }
    }
}

internal static class RecordedLogsExtensions
{
    /// <summary>Sends the fixture's logging to a recorder; call it after <c>AddKHostTestDefaults</c>.</summary>
    public static RecordedLogs RecordLogs(this BunitContext context)
    {
        var logs = new RecordedLogs();
        context.Services.AddSingleton<ILoggerFactory>(new LoggerFactory([logs]));
        return logs;
    }
}
