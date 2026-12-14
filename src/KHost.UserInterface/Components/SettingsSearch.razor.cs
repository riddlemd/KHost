using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components;

/// <summary>Which settings a <see cref="SettingsSearch"/> looks through.</summary>
public enum SettingsSearchProfile
{
    /// <summary>The App Settings page's panels.</summary>
    App,

    /// <summary>The Edit Venue dialog's sections.</summary>
    Venue,
}

/// <summary>A search box that shows only the settings matching what is typed (names, descriptions and
/// section names), handed to <c>wwwroot/js/settings-search.js</c> once rendered.</summary>
/// <remarks>The script owns the box's value: a re-render never empties it, and closing the dialog or
/// leaving the page lets the script go, putting every row back. Ctrl/Cmd+F jumps to it.</remarks>
public partial class SettingsSearch : IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public SettingsSearchProfile Profile { get; set; }

    private ElementReference _root;
    private IJSObjectReference? _handle;
    private bool _disposed;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        try
        {
            var handle = await JS.InvokeAsync<IJSObjectReference>("KHostSettingsSearch.attach", _root,
                Profile == SettingsSearchProfile.Venue ? "venue" : "app");

            // Disposed while the attach was on its way: let it go at once.
            if (_disposed) await ReleaseAsync(handle);
            else _handle = handle;
        }
        catch (JSDisconnectedException)
        {
            // The window is closing; there is no page left to search.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_handle is { } handle)
        {
            _handle = null;
            await ReleaseAsync(handle);
        }

        GC.SuppressFinalize(this);
    }

    private static async Task ReleaseAsync(IJSObjectReference? handle)
    {
        if (handle is null) return;

        try
        {
            await handle.InvokeVoidAsync("detach");
            await handle.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The circuit went with the window: nothing on the page to put back.
        }
    }
}
