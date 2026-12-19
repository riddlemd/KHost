using Microsoft.Extensions.Logging;

namespace KHost.UnitTests;

/// <summary>Holds every warning until released, standing in for work that is slow to give up, so a test can act
/// while a background write is still inside its catch.</summary>
internal sealed class HeldWarningLogger : ILogger, IDisposable
{
    private int _warnings;

    public ManualResetEventSlim Entered { get; } = new();
    public ManualResetEventSlim Release { get; } = new();
    public int Warnings => Volatile.Read(ref _warnings);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel != LogLevel.Warning) return;

        Entered.Set();
        Release.Wait(TimeSpan.FromSeconds(10));
        Interlocked.Increment(ref _warnings);
    }

    // Only lets a held warning go: disposing the events could fault a timer thread still inside Wait.
    public void Dispose() => Release.Set();
}
