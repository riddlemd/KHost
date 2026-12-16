using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components;

public partial class SplitButton : IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public EventCallback<MouseEventArgs> OnClick { get; set; }
    [Parameter] public RenderFragment? Text { get; set; }
    [Parameter] public RenderFragment? Buttons { get; set; }
    /// <summary>Disables the whole control, dropdown included.</summary>
    [Parameter] public bool Disabled { get; set; }

    /// <summary>Disables only the primary action: the dropdown may still offer deleting.</summary>
    [Parameter] public bool PrimaryDisabled { get; set; }
    [Parameter] public string Class { get; set; } = "";
    [Parameter] public string? Title { get; set; }

    private ElementReference _rootRef;
    private ElementReference _menuRef;
    private DropdownMenuScript? _script;

    private bool _open;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_open)
            await (_script ??= new DropdownMenuScript(JS)).PositionMenuAsync(_rootRef, _menuRef);
    }

    private void ToggleMenu() => _open = !_open;
    private void CloseMenu() => _open = false;

    public async ValueTask DisposeAsync()
    {
        if (_script is not null)
            await _script.DisposeAsync();
    }
}
