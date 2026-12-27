using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;

namespace KHost.UnitTests.Domain.Services.NightLog;

/// <summary>Keeps what services record, in order, with the real scope rule, so a test reads the
/// events without a database or the background writer.</summary>
internal sealed class RecordingNightLog : INightLog
{
    private readonly List<NightEvent> _events = [];
    private readonly AsyncLocal<Frame?> _scope = new();

    public IReadOnlyList<NightEvent> Events
    {
        get { lock (_events) return [.. _events]; }
    }

    public void Record(NightEvent nightEvent)
    {
        if (_scope.Value is { } frame && nightEvent.Kind is NightEventKind.SingerLeft or NightEventKind.SingerMovedUp or NightEventKind.SingerMovedDown)
        {
            if (frame.RecordAs is not { } kind) return;
            nightEvent.Kind = kind;
        }

        lock (_events) _events.Add(nightEvent);
    }

    public IDisposable Scope(NightEventKind? recordAs)
    {
        var outer = _scope.Value;
        _scope.Value = new Frame(recordAs);
        return new Exit(() => _scope.Value = outer);
    }

    public Task<IReadOnlyList<NightEvent>> ReadTonightAsync() => Task.FromResult(Events);

    public Task<IReadOnlyList<NightEvent>> ReadNightAsync(DateTime nightStartedAtUtc) => Task.FromResult(Events);

    public Task FlushAsync() => Task.CompletedTask;

    private sealed record Frame(NightEventKind? RecordAs);

    private sealed class Exit(Action exit) : IDisposable
    {
        public void Dispose() => exit();
    }
}
