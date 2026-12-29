using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>Opens "What's new" by itself on the first console drawn after an update, but only while
/// nothing plays and nobody is queued. A start in the middle of a show (the queue survives a restart)
/// gets the banner instead (<see cref="FlashBanner"/>), so the dialog never covers the console mid-show.</summary>
public partial class WhatsNewOpener
{
    [Inject] private IWhatsNew WhatsNew { get; set; } = default!;
    [Inject] private IDialogService Dialogs { get; set; } = default!;
    [Inject] private IPlaybackService Playback { get; set; } = default!;
    [Inject] private ISingerQueueService Queue { get; set; } = default!;

    /// <summary>Nothing on the main channel and nobody waiting.</summary>
    internal static bool IsQuiet(IPlaybackService playback, ISingerQueueService queue)
        => playback.State == PlaybackState.Stopped && queue.Users.Count == 0;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || WhatsNew.Pending is not { } pending || !IsQuiet(Playback, Queue)) return;
        if (!WhatsNew.TryOffer()) return;

        await WhatsNewDialogs.ShowAsync(Dialogs, WhatsNew, pending);
    }
}

/// <summary>Opens the dialog the same way from the opener, the banner and About.</summary>
internal static class WhatsNewDialogs
{
    public static Task ShowAsync(IDialogService dialogs, IWhatsNew whatsNew, WhatsNewRange range)
    {
        whatsNew.IsShowing = true;
        return dialogs.ShowWhatsNewAsync(range, () =>
        {
            whatsNew.IsShowing = false;
            // Seen only when what's waiting is what was shown: About opened for this version alone
            // while an update range waits leaves the banner up.
            if (whatsNew.Pending == range) whatsNew.MarkSeen();
        });
    }
}
