using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Startup;

/// <summary>Holds the console window's close until the host answers "Close KHost?".</summary>
/// <remarks>
/// <para>The window's ✕, Cmd+Q and the Exit menu all reach the window's Closing, which this cancels the
/// first time and then asks. The answer goes to <see cref="ICloseIntent"/> for the shutdown steps, and the
/// window is closed again from code, which this lets through.</para>
/// <para>A stop the host started itself (an update, the OS) calls <see cref="Approve"/> first, so nobody is
/// asked and the queue is kept. With no console page to ask in (still loading, failed, crashed or hung),
/// the system's own message box asks instead, so a broken page never traps the window open. A page that
/// dies while its question is up is the same: the next close asks in the box.</para>
/// </remarks>
internal sealed class ConsoleCloseGuard
{
    private readonly IDialogService _dialogs;
    private readonly ISingerQueueService _queue;
    private readonly IPerformanceService _performances;
    private readonly ICloseIntent _intent;
    private readonly Func<Task<CloseChoice>> _askNatively;
    private readonly Func<bool> _pageCanAsk;
    private readonly ILogger _logger;

    private volatile bool _approved;
    private int _asking;
    private int _askingNatively;

    internal ConsoleCloseGuard(
        IDialogService dialogs,
        ISingerQueueService queue,
        IPerformanceService performances,
        ICloseIntent intent,
        Func<Task<CloseChoice>> askNatively,
        Func<bool> pageCanAsk,
        ILogger logger)
    {
        _dialogs = dialogs;
        _queue = queue;
        _performances = performances;
        _intent = intent;
        _askNatively = askNatively;
        _pageCanAsk = pageCanAsk;
        _logger = logger;
    }

    /// <summary>The question in flight, if any; done once it has been put, not once it is answered.</summary>
    internal Task Asking { get; private set; } = Task.CompletedTask;

    /// <summary>Lets every close through without asking: for a stop KHost started itself.</summary>
    internal void Approve() => _approved = true;

    /// <summary>The window's Closing: true lets it close, false holds it while the host is asked.</summary>
    /// <param name="closeWindow">Closes the window again once the host has answered Close or Restart.</param>
    internal bool OnClosing(Action closeWindow)
    {
        if (_approved) return true;

        if (Interlocked.Exchange(ref _asking, 1) == 1)
        {
            // A question put to a page that has since crashed or hung will never be answered; the box takes
            // over. Otherwise a second ✕ or Cmd+Q waits on the same question.
            if (!ConsoleCanAsk() && Interlocked.Exchange(ref _askingNatively, 1) == 0)
                Asking = AskNativelyAsync(closeWindow);
            return false;
        }

        Asking = ConsoleCanAsk() ? AskAsync(closeWindow) : AskNativelyAsync(closeWindow);
        return false;
    }

    private bool ConsoleCanAsk()
    {
        try
        {
            return _dialogs.HasConsole && _pageCanAsk();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not tell whether the console page can ask; asking in the system box");
            return false;
        }
    }

    private async Task AskNativelyAsync(Action closeWindow)
    {
        Interlocked.Exchange(ref _askingNatively, 1);
        try
        {
            var choice = await _askNatively();
            if (choice == CloseChoice.None) Cancelled();
            else Answer(choice, closeWindow);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not ask whether to close KHost");
            Cancelled();
        }
    }

    private async Task AskAsync(Action closeWindow)
    {
        try
        {
            var songs = await QueuedSongCountAsync();
            await _dialogs.ShowCloseKHostAsync(
                _queue.Users.Count,
                songs,
                onCloseKHost: () => { Answer(CloseChoice.Close, closeWindow); return Task.CompletedTask; },
                onRestart: () => { Answer(CloseChoice.Restart, closeWindow); return Task.CompletedTask; },
                onCancel: Cancelled);
        }
        catch (Exception ex)
        {
            // A question that cannot be put must not trap the window: the next close asks again.
            _logger.LogWarning(ex, "Could not ask whether to close KHost");
            Cancelled();
        }
    }

    private async Task<int> QueuedSongCountAsync()
    {
        try
        {
            return (await _performances.ReadQueuedAsync()).Count;
        }
        catch (Exception ex)
        {
            // Only the line in the dialog is lost; the question still matters more.
            _logger.LogWarning(ex, "Could not count the queued songs for the close dialog");
            return 0;
        }
    }

    private void Answer(CloseChoice choice, Action closeWindow)
    {
        _intent.Choose(choice);
        _approved = true;
        _logger.LogInformation("Closing KHost: the host chose {Choice}", choice);
        closeWindow();
    }

    private void Cancelled()
    {
        _logger.LogInformation("KHost stays open: the host cancelled the close");
        Interlocked.Exchange(ref _askingNatively, 0);
        Interlocked.Exchange(ref _asking, 0);
    }
}
