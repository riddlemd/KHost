using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using System.Runtime.CompilerServices;

namespace KHost.UserInterface.Services;

/// <summary>The console's one way to start a queued turn, shared by the Play Next button and the
/// selected singer's play button, so a new guard lands on both.</summary>
public static class PlaybackStarts
{
    /// <summary>Loads <paramref name="performance"/> and plays it. Does nothing for a song that is
    /// not Ready, asks for a screen when none is connected, and says so when the start fails.</summary>
    /// <param name="retry">What the error dialog's Retry runs: the caller's own start, so it reads
    /// the queue again rather than replaying a turn that may have moved.</param>
    /// <param name="logger">Where a Retry that fails is written: nothing awaits it.</param>
    public static async Task LoadAndPlayAsync(
        this IPlaybackService playback, IDialogService dialogs, Performance performance, Media media, Func<Task> retry,
        ILogger logger)
    {
        // Not just the disabled button: cached media can be a render behind a status change.
        // LoadAsync guards too, but a no-op falls through to PlayAsync, resuming the old performance.
        if (media.Status != MediaStatus.Ready)
            return;

        // Taken before the first await, so two presses can't both get past it. A second start of
        // the same turn only reloads the song under the first one; dropped, the first plays on.
        var gate = Gates.GetValue(playback, _ => new StartGate());
        if (Interlocked.CompareExchange(ref gate.Starting, 1, 0) != 0)
        {
            logger.LogInformation("Start ignored: the last one is still starting");
            return;
        }

        KHostException? failed = null;
        var noScreens = false;

        try
        {
            // Before Load, which already moves the singer to the top and locks the slot.
            if (!await playback.HasConnectedScreenAsync())
            {
                noScreens = true;
            }
            else
            {
                try
                {
                    await playback.LoadAsync(performance, media);
                    await playback.PlayAsync();
                }
                catch (KHostException ex)
                {
                    failed = ex;
                }
            }
        }
        finally
        {
            // Let go before any dialog: its Retry, or a start once a screen is up, must go ahead.
            Volatile.Write(ref gate.Starting, 0);
        }

        if (noScreens)
        {
            await dialogs.ShowNoScreensAsync();
        }
        else if (failed is not null)
        {
            // Nothing reached the screens, so the host has to be told rather than left watching a
            // queue that looks like it started.
            await dialogs.ShowErrorAsync(failed, title: "Couldn't start this song", onRetry: () => _ = RetryAsync(retry, logger));
        }
    }

    /// <summary>Whether a start is under way on a playback service: one each, held weakly so a
    /// service that goes away takes its guard with it.</summary>
    private static readonly ConditionalWeakTable<IPlaybackService, StartGate> Gates = new();

    private sealed class StartGate
    {
        public int Starting;
    }

    /// <summary>The dialog's Retry returns at once, so nothing awaits the start it runs. A KHostException is
    /// shown by that start itself; anything else would fault a task nobody reads, so it is logged here.</summary>
    private static async Task RetryAsync(Func<Task> retry, ILogger logger)
    {
        try
        {
            await retry();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Retrying a song start failed");
        }
    }
}
