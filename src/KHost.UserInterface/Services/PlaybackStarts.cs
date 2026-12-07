using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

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

        // Before Load, which already moves the singer to the top and locks the slot.
        if (!await playback.HasConnectedScreenAsync())
        {
            await dialogs.ShowNoScreensAsync();
            return;
        }

        try
        {
            await playback.LoadAsync(performance, media);
            await playback.PlayAsync();
        }
        catch (KHostException ex)
        {
            // Nothing reached the screens, so the host has to be told rather than left watching a
            // queue that looks like it started.
            await dialogs.ShowErrorAsync(ex, title: "Couldn't start this song", onRetry: () => _ = RetryAsync(retry, logger));
        }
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
