using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>A dialog editing a form: Save checks the form and saves only what passes.</summary>
/// <remarks>The dialog builds <see cref="EditContext"/> from its model when it opens, binds its
/// <c>EditForm</c> to it with <c>OnValidSubmit="SaveAsync"</c> (Enter in a field), and points its
/// Save button at <see cref="SubmitAsync"/>, since that button sits outside the form.</remarks>
public abstract class EditDialogBase : DialogBase
{
    /// <summary>The form's state; set by the dialog before its first render.</summary>
    protected EditContext EditContext { get; set; } = default!;

    // Resolved only when Esc needs it, so a dialog rendered without a dialog service still renders.
    [Inject] private IServiceProvider Services { get; set; } = default!;

    /// <summary>Esc: closes when nothing was changed, else asks (save, discard, or stay). The header X
    /// still closes outright; a key pressed by mistake must not cost the host their edit.</summary>
    protected async Task EscapeAsync()
    {
        if (EditContext?.IsModified() != true || Services.GetService<IDialogService>() is not { } dialogs)
        {
            await CloseAsync();
            return;
        }

        await dialogs.ShowUnsavedChangesAsync(onSave: SubmitAsync, onDiscard: CloseAsync);
    }

    /// <summary>The Save button: saves when the form is valid, else
    /// <see cref="OnInvalidSubmit"/>.</summary>
    protected async Task SubmitAsync()
    {
        if (EditContext.Validate())
            await SaveAsync();
        else
            OnInvalidSubmit();
    }

    /// <summary>Hands the edit to the caller once; never closes (see <see cref="DialogBase"/>). A
    /// save the store refuses is the dialog's to show, staying open on what was typed.</summary>
    protected abstract Task SaveAsync();

    /// <summary>After a Save the form did not pass; its messages are already on the fields.</summary>
    protected virtual void OnInvalidSubmit()
    {
    }
}
