using System.Text.Json.Nodes;
using KHost.Domain.Services;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>Where an Edit Venue preview's page comes from.</summary>
internal static class ScreenPreviewFrame
{
    /// <summary>The host's own web address, as the screen's media is. The console window itself is
    /// served on Riftway's app:// scheme, which answers every path it does not know with the
    /// console's own page, so a relative address would load the console inside the frame. Relative
    /// only when the address is not known (tests).</summary>
    public static string SourceFor(IServiceProvider services)
        => services.GetService<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>()?.CurrentValue.BaseAddress is { Length: > 0 } address
            ? $"{address.TrimEnd('/')}{ScreenPreviewEndpoints.Path}"
            : ScreenPreviewEndpoints.Path;
}

/// <summary>An Edit Venue section's preview: the screen's own page in an iframe, driven through
/// screen-preview.js. The Screen layout and "Up next" sections share it, so both draw the venue
/// alike; each adds only its own messages (the moment, the backdrop).</summary>
/// <typeparam name="TOwner">The section, which takes the page's posts.</typeparam>
internal sealed class ScreenPreviewFrame<TOwner> : IAsyncDisposable where TOwner : class
{
    // What the page last got, by message key, so an edit sends only what it changed.
    private readonly Dictionary<string, string> _sent = [];
    private IJSObjectReference? _module;
    private DotNetObjectReference<TOwner>? _self;
    private bool _disposed;

    /// <summary>The iframe, set by the section's <c>@ref</c>.</summary>
    public ElementReference Frame { get; set; }

    /// <summary>The script is in and the frame hooked up, and the section is still open.</summary>
    public bool IsAttached => _module is not null && !_disposed;

    /// <summary>Imports the script and hooks the frame up, the page's posts going to
    /// <paramref name="onPost"/> on <paramref name="owner"/>. False when the section closed while
    /// the script loaded.</summary>
    public async Task<bool> AttachAsync(IJSRuntime js, TOwner owner, string onPost)
    {
        var module = await js.InvokeAsync<IJSObjectReference>("import", "/js/screen-preview.js");
        if (module is null) return false;

        // Closed while the script loaded: DisposeAsync found nothing to detach, so hooking the frame
        // up now would leave the closed section listening to it.
        if (_disposed)
        {
            await module.DisposeAsync();
            return false;
        }

        _module = module;
        _self = DotNetObjectReference.Create(owner);
        await _module.InvokeVoidAsync("attach", Frame, _self, onPost);
        return true;
    }

    public async Task PostAsync(JsonObject message)
    {
        if (!IsAttached) return;

        await _module!.InvokeVoidAsync("post", Frame, message);
    }

    /// <summary>Sends the page whatever of the venue changed since it was last sent.</summary>
    /// <param name="model">The dialog's model, unsaved edits included.</param>
    /// <param name="hostName">The host picked tonight, for the marquee's <c>{host-name}</c>.</param>
    public async Task SyncAsync(EditVenueModel model, string? hostName = null)
    {
        if (!IsAttached) return;

        // Each logo from its own setting; the placeholder image is the idle card's, never a logo.
        var venueLogoUrl = model.VenueLogoMediaId is { } venueLogo ? MediaImageEndpoints.PathFor(venueLogo) : null;
        var hostLogoUrl = model.HostLogoMediaId is { } hostLogo ? MediaImageEndpoints.PathFor(hostLogo) : null;
        var changed = new JsonArray();
        foreach (var message in ScreenPreviewMessages.Build(model, venueLogoUrl, hostName, hostLogoUrl))
        {
            var key = ScreenPreviewMessages.KeyOf(message);
            var json = message.ToJsonString();
            if (_sent.TryGetValue(key, out var last) && last == json) continue;

            _sent[key] = json;
            changed.Add(message);
        }

        if (changed.Count > 0)
            await PostAsync(new JsonObject { ["khostPreview"] = "messages", ["messages"] = changed });
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;

        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", Frame);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The window went first; nothing is left to stop.
        }

        _self?.Dispose();
    }
}
