using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>What every dialog <see cref="DialogHost"/> opens shares: whether it is open, and
/// closing it. A dialog takes it through <c>@inherits</c> on its <c>.razor</c>.</summary>
/// <remarks>Closing reports a dismissal, which <see cref="DialogHost"/> hands the caller as a cancel.
/// So a dialog's answer (confirm, submit, save, retry) never closes it as well: it answers once and
/// <see cref="DialogHost"/> closes after.</remarks>
public abstract class DialogBase : ComponentBase
{
    [Parameter] public bool IsOpen { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>Cancel, Dismiss, the header X: closes and tells the caller.</summary>
    public virtual async Task CloseAsync()
    {
        IsOpen = false;

        await OnClose.InvokeAsync();
    }
}
