using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using KHost.UserInterface.Endpoints;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The Preview panel's body (<see cref="PreviewPanel"/>): a square frame of the screen page built with
/// <see cref="KHost.LocalScreen.ScreenPageOptions.HostDisplay"/>, which follows the room's screen by
/// itself (<see cref="Services.HostDisplay.HostDisplayFeed"/>). Here only the console's own word on
/// whether the square can be seen is added (<c>wwwroot/js/host-display-frame.js</c>).</summary>
public partial class HostLyricsDisplay : IAsyncDisposable
{
    internal const string Module = "/js/host-display-frame.js";

    [Inject] private IServiceProvider Services { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ElementReference _frame;
    private IJSObjectReference? _module;
    private bool _disposed;

    /// <summary>The page's address, on the host's own web address.</summary>
    private string Source => HostDisplayEndpoints.SourceFor(Services);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        var module = await JS.InvokeAsync<IJSObjectReference>("import", Module);

        // Gone while the script loaded: nothing is left to watch.
        if (_disposed || module is null)
        {
            if (module is not null) await module.DisposeAsync();
            return;
        }

        _module = module;
        await _module.InvokeVoidAsync("attach", _frame);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_module is null) return;

        try
        {
            await _module.InvokeVoidAsync("detach", _frame);
            await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The window went first: nothing left to detach from.
        }

        _module = null;
    }
}
