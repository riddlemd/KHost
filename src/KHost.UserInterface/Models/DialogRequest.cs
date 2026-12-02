using KHost.Abstractions.Models;

namespace KHost.UserInterface.Models;

public abstract record BaseDialogRequest
{
    protected BaseDialogRequest(Action? onClose)
    {
        OnClose = onClose;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public Action? OnClose { get; }

    /// <summary>What closing it without an answer reports, as the header's X does: what a caller
    /// awaiting the dialog hears when it fails.</summary>
    public virtual Action? OnDismiss => OnClose;
}
