namespace KHost.Domain.Services.Playback;

/// <summary>The time one load's pre-load steps have between them: each step gets what the steps
/// before it left.</summary>
/// <remarks>Counts only the time spent inside the steps, not the work between them (the encode
/// has its own, longer limit). Used by one load at a time, step after step, so it needs no lock.</remarks>
internal sealed class PreLoadBudget
{
    private readonly TimeProvider _time;
    private TimeSpan _spent;

    public PreLoadBudget(TimeSpan length, TimeProvider time)
    {
        Length = length;
        _time = time;
    }

    /// <summary>The whole budget, as the host is told it.</summary>
    public TimeSpan Length { get; }

    /// <summary>What is left for the next step; zero once it has run out.</summary>
    public TimeSpan Left => _spent >= Length ? TimeSpan.Zero : Length - _spent;

    /// <summary>Starts timing one step; disposing the result charges the time it took.</summary>
    public IDisposable Step() => new Charge(this, _time.GetTimestamp());

    private sealed class Charge(PreLoadBudget budget, long startedAt) : IDisposable
    {
        private bool _charged;

        public void Dispose()
        {
            if (_charged) return;
            _charged = true;
            budget._spent += budget._time.GetElapsedTime(startedAt);
        }
    }
}
