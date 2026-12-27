namespace KHost.Domain.Services;

/// <summary>What the host chose when KHost was asked to close.</summary>
public enum CloseChoice
{
    /// <summary>Nobody was asked: an update, the OS shutting down, Ctrl+C. The queue is kept.</summary>
    None,

    /// <summary>Close: the queue and its waiting songs are cleared on the way down.</summary>
    Close,

    /// <summary>Restart: KHost opens again with the queue as it was.</summary>
    Restart,
}

/// <summary>The host's answer to "Close KHost?", read by the shutdown steps.</summary>
/// <remarks>One per run. Unanswered is <see cref="CloseChoice.None"/>, which keeps the queue, so a
/// close nobody confirmed never wipes it.</remarks>
public interface ICloseIntent
{
    CloseChoice Choice { get; }

    /// <summary>Records the answer; the last one given wins.</summary>
    void Choose(CloseChoice choice);
}

public sealed class CloseIntent : ICloseIntent
{
    private volatile int _choice;

    public CloseChoice Choice => (CloseChoice)_choice;

    public void Choose(CloseChoice choice) => _choice = (int)choice;
}
