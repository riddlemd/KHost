using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>A dialog editing a form: Save checks the form and saves only what passes.</summary>
/// <remarks>The dialog builds <see cref="EditContext"/> from its model when it opens, binds its
/// <c>EditForm</c> to it with <c>OnValidSubmit="SubmitAsync"</c> (Enter in a field), and points its
/// Save button at <see cref="SubmitAsync"/> too, since that button sits outside the form.</remarks>
public abstract class EditDialogBase : DialogBase
{
    // The draft as it stood once the dialog had read what it edits; Esc compares against it.
    private string? _opened;

    // A save is running; another press waits for nothing and does nothing.
    private bool _saving;

    /// <summary>The form's state; set by the dialog before its first render.</summary>
    protected EditContext EditContext { get; set; } = default!;

    /// <summary>Everything Save would store: the form's model, unless the dialog keeps part of its
    /// edit outside the form (Edit Performance's key and tempo) and hands that back here too.</summary>
    protected virtual object? Draft => EditContext?.Model;

    // Resolved only when Esc needs it, so a dialog rendered without a dialog service still renders.
    [Inject] private IServiceProvider Services { get; set; } = default!;

    public override async Task SetParametersAsync(ParameterView parameters)
    {
        await base.SetParametersAsync(parameters);

        // After OnInitialized(Async) has filled the draft. Once: DialogHost makes a fresh dialog
        // per open, so a later parameter pass is the same open.
        _opened ??= DraftSnapshot.Of(Draft);
    }

    /// <summary>Esc: closes when nothing was changed, else asks (save, discard, or stay). The header X
    /// still closes outright; a key pressed by mistake must not cost the host their edit.</summary>
    protected async Task EscapeAsync()
    {
        if (!HasChanges() || Services.GetService<IDialogService>() is not { } dialogs)
        {
            await CloseAsync();
            return;
        }

        await dialogs.ShowUnsavedChangesAsync(onSave: SubmitAsync, onDiscard: CloseAsync);
    }

    /// <summary>The Save button (and Enter, through the form): saves when the form is valid, else
    /// <see cref="OnInvalidSubmit"/>. A second press while a save is running is ignored.</summary>
    protected async Task SubmitAsync()
    {
        if (EditContext.Validate())
            await OneAtATimeAsync(SaveAsync);
        else
            OnInvalidSubmit();
    }

    /// <summary>Runs <paramref name="save"/> unless a save is already running: a double click on Save
    /// lands its second click while the first is still writing, and would store the edit twice.
    /// A save that finished, or was refused, can be pressed again.</summary>
    /// <remarks>For a save started from anything but Save (Edit Venue's "Save to"), so it waits its
    /// turn with Save's.</remarks>
    protected async Task OneAtATimeAsync(Func<Task> save)
    {
        if (_saving)
            return;

        _saving = true;
        try
        {
            await save();
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Hands the edit to the caller once; never closes (see <see cref="DialogBase"/>). A
    /// save the store refuses is the dialog's to show, staying open on what was typed.</summary>
    protected abstract Task SaveAsync();

    /// <summary>After a Save the form did not pass; its messages are already on the fields.</summary>
    protected virtual void OnInvalidSubmit()
    {
    }

    /// <summary>The form heard a change, or the draft differs from what opened: a control that writes
    /// the model directly (a color picker, a preset button, a plain checkbox) never tells the form.</summary>
    private bool HasChanges()
        => EditContext?.IsModified() == true
            || (_opened is not null && DraftSnapshot.Of(Draft) != _opened);
}
