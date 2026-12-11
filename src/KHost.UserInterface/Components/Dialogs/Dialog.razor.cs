using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

public partial class Dialog
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    // Looked up, not injected: a dialog drawn where no settings service exists still renders.
    [Inject] private IServiceProvider Services { get; set; } = default!;

    private const string _rootClassName = "kh-dialog";
    private ElementReference _dialogRef;
    private bool _prevIsOpen;

    [Parameter] public bool IsOpen { get; set; }

    /// <summary>Esc closes it as the header X does (or runs <see cref="OnEscape"/>). On for every
    /// dialog; an open ComboBox menu or other popup takes its own Esc first (shortcuts.js).</summary>
    /// <remarks>A click outside the dialog does the same when App Settings → Hosting Dashboard turns it
    /// on (<see cref="AppSettings.CloseDialogsOnOutsideClick"/>), so a dialog Esc cannot close is not
    /// closed by a click either.</remarks>
    [Parameter] public bool CloseOnEscape { get; set; } = true;

    /// <summary>What Esc does instead of closing: an edit dialog asks before dropping changes.</summary>
    [Parameter] public EventCallback OnEscape { get; set; }
    [Parameter] public string Class { get; set; } = "";

    [Parameter] public RenderFragment? Header { get; set; }
    /// <summary>A strip under the header that stays put while the body scrolls.</summary>
    [Parameter] public RenderFragment? SubHeader { get; set; }

    [Parameter] public RenderFragment? Body { get; set; }
    [Parameter] public RenderFragment? Footer { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>Read as the dialog is drawn: a change saved in App Settings applies to the next dialog opened.</summary>
    private bool ClosesOnOutsideClick
        => CloseOnEscape && Services.GetService<IAppSettingsService>() is { Current: { CloseDialogsOnOutsideClick: true } };

    public async Task CloseAsync()
    {
        IsOpen = false;

        await OnClose.InvokeAsync();
    }

    private async Task EscapeAsync()
    {
        if (OnEscape.HasDelegate)
            await OnEscape.InvokeAsync();
        else
            await CloseAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (IsOpen && !_prevIsOpen)
            await JS.InvokeVoidAsync("focusFirstInput", _dialogRef);

        _prevIsOpen = IsOpen;
    }
}
