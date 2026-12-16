using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components;

/// <summary>The menus' positioning script (dropdown-menu.js), imported when a menu first opens and
/// kept for its later opens. Never on first render: a results table draws a menu per row (up to
/// 300), and most never open.</summary>
internal sealed class DropdownMenuScript(IJSRuntime js) : IAsyncDisposable
{
    // How long a closing menu waits for an import still on its way before letting it go.
    private static readonly TimeSpan ReleaseWait = TimeSpan.FromSeconds(5);

    // One import, shared by every place asked for while it is on its way.
    private Task<IJSObjectReference>? _import;
    private bool _disposed;

    /// <summary>Places the open menu against its trigger.</summary>
    public async Task PositionMenuAsync(ElementReference anchor, ElementReference menu)
    {
        _import ??= js.InvokeAsync<IJSObjectReference>("import", "/js/dropdown-menu.js").AsTask();
        var module = await _import;

        // Closed while importing: DisposeAsync releases the module.
        if (_disposed) return;

        await module.InvokeVoidAsync("positionMenu", anchor, menu);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_import is null) return;

        try
        {
            var module = await _import.WaitAsync(ReleaseWait);
            await module.DisposeAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TimeoutException or TaskCanceledException)
        {
            // The import failed or never landed, or the circuit is gone: nothing left to release.
        }
    }
}
