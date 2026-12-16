using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components;

public partial class DropdownMenu : IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public RenderFragment? Trigger { get; set; }
    [Parameter] public RenderFragment? Items { get; set; }
    [Parameter] public string Class { get; set; } = "";
    [Parameter] public string? Title { get; set; }

    /// <summary>Names a trigger that shows only an icon; null leaves it to the trigger's text.</summary>
    [Parameter] public string? AriaLabel { get; set; }

    /// <summary>Set false for menus holding toggles, which should survive being clicked.</summary>
    [Parameter] public bool CloseOnItemClick { get; set; } = true;

    /// <summary>Raised on open/close; without it a consumer never re-renders content inside.</summary>
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    private bool _open;

    private ElementReference _rootRef;
    private ElementReference _menuRef;
    private DropdownMenuScript? _script;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_open)
            await (_script ??= new DropdownMenuScript(JS)).PositionMenuAsync(_rootRef, _menuRef);
    }

    public void Close()
    {
        if (!_open) return;

        SetOpen(false);
        StateHasChanged();
    }

    private void Toggle() => SetOpen(!_open);

    private void OnMenuClick()
    {
        if (CloseOnItemClick)
            SetOpen(false);
    }

    private void SetOpen(bool open)
    {
        if (_open == open) return;

        _open = open;
        _ = OpenChanged.InvokeAsync(open);
    }

    public async ValueTask DisposeAsync()
    {
        if (_script is not null)
            await _script.DisposeAsync();
    }
}
