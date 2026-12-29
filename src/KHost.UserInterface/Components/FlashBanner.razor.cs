using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

public partial class FlashBanner : IDisposable
{
    /// <summary>Long enough to notice and read, short enough not to sit over the queue.</summary>
    private const int SuccessVisibleMilliseconds = 4000;

    /// <summary>Warnings and errors get longer on screen: the host is more likely to be mid-task
    /// when one appears and needs a moment before it reads as background noise.</summary>
    private const int WarningVisibleMilliseconds = 8000;

    /// <summary>Test seam: a mutation sweep or an auto-dismiss assertion swaps this for something
    /// that resolves at once, rather than waiting out the real duration.</summary>
    internal Func<int, Task> Delay { get; set; } = ms => Task.Delay(ms);

    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    // Optional: only the window registers the update service; --headless and tests may not.
    [Inject] private IServiceProvider Services { get; set; } = default!;

    private AppUpdateService? Updates { get; set; }

    // Optional, like Updates: a test rendering the banner alone needn't register it.
    private IWhatsNew? WhatsNew { get; set; }

    private IDialogService? Dialogs { get; set; }

    private WhatsNewRange? WhatsNewWaiting => WhatsNew is { IsShowing: false, Pending: { } pending } ? pending : null;

    private readonly SubscriptionSet _subscriptions = new();

    // Touched only on the renderer's dispatcher: a flash arrives on whichever thread showed it,
    // and a countdown ends on a timer's, and a plain set taken from both at once can lose an id.
    private readonly HashSet<Guid> _counting = [];

    protected override void OnInitialized()
    {
        _subscriptions.Add(Broker.Subscribe<FlashChanged>(OnFlashChanged));
        Updates = Services.GetService<AppUpdateService>();
        if (Updates is not null) Updates.Changed += OnUpdateChanged;
        WhatsNew = Services.GetService<IWhatsNew>();
        Dialogs = Services.GetService<IDialogService>();
        if (WhatsNew is not null) WhatsNew.Changed += OnUpdateChanged;
    }

    private Task OpenWhatsNewAsync()
        => WhatsNewWaiting is { } waiting && Dialogs is not null
            ? WhatsNewDialogs.ShowAsync(Dialogs, WhatsNew!, waiting)
            : Task.CompletedTask;

    private void DismissWhatsNew() => WhatsNew?.MarkSeen();

    private void OnUpdateChanged() => _ = InvokeAsync(StateHasChanged);


    private void OnFlashChanged(FlashChanged flashChanged) => _ = InvokeAsync(() =>
    {
        foreach (var message in Flash.Messages)
        {
            // One countdown per message: a second Show while the first is still up must not reset
            // or duplicate the timer already running for it.
            if (_counting.Add(message.Id))
                _ = WithdrawAsync(message);
        }

        StateHasChanged();
    });

    private async Task WithdrawAsync(FlashMessage message)
    {
        var visibleMilliseconds = message.Type == FlashType.Success
            ? SuccessVisibleMilliseconds
            : WarningVisibleMilliseconds;

        await Delay(visibleMilliseconds);

        await InvokeAsync(() => _counting.Remove(message.Id));
        Flash.Dismiss(message);
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        if (Updates is not null) Updates.Changed -= OnUpdateChanged;
        if (WhatsNew is not null) WhatsNew.Changed -= OnUpdateChanged;
    }
}
