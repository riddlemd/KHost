using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services;
using KHost.UserInterface.Messaging;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>A plugin's own page (manifest <c>pages</c>) in a dialog: an iframe on the console's own origin that
/// sizes, titles and closes the dialog through page-kit.js's posts, and hears theme switches.</summary>
/// <remarks>The posts are read by <c>wwwroot/js/plugin-page-dialog.js</c>, which takes only this frame's own
/// window on the console's origin in the kit's shape; the values are checked again here.</remarks>
public partial class PluginPageDialog : IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;

    [Parameter] public bool IsOpen { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter, EditorRequired] public string PluginId { get; set; } = "";
    [Parameter, EditorRequired] public PluginPage Page { get; set; } = default!;

    internal const string DefaultIcon = "window";

    /// <summary>The frame's height before the page says, and the bounds of what it may say.</summary>
    internal const int StartHeight = 420;
    internal const int MinHeight = 80;
    internal const int MaxHeight = 10000;
    internal const int MaxTitleLength = 200;

    private readonly SubscriptionSet _subscriptions = new();
    private ElementReference _frame;
    private IJSObjectReference? _module;
    private DotNetObjectReference<PluginPageDialog>? _self;
    private bool _disposed;

    internal string _title = "";
    internal int _height = StartHeight;

    /// <summary>The page's address, relative: it loads on the console's own origin, in the window and in a tab.</summary>
    internal string Source => PluginPages.UrlFor(PluginId, Page);

    /// <summary>The same page for a browser tab. The window opens only web addresses in the browser, so there it
    /// is the host's own web address; a tab keeps the console's origin.</summary>
    internal string TabSource
        => Services.GetService<IConfiguration>()?.GetValue<bool>(Program.NativeShellKey) == true
           && Services.GetService<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>()?.CurrentValue.BaseAddress is { Length: > 0 } address
            ? $"{address.TrimEnd('/')}{Source}"
            : Source;

    protected override void OnInitialized()
    {
        _title = Page.Title;
        _subscriptions.Add(Broker.Subscribe<ThemeChanged>(_ => InvokeAsync(NotifyThemeAsync)));
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        var module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/plugin-page-dialog.js");

        // Closed while the script loaded: nothing may listen to a frame that is gone.
        if (module is null) return;
        if (_disposed)
        {
            await module.DisposeAsync();
            return;
        }

        _module = module;
        _self = DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("attach", _frame, _self, new
        {
            resize = nameof(OnPageResized),
            title = nameof(OnPageTitled),
            close = nameof(OnPageClosedAsync),
        });
    }

    /// <summary>The page's height, held between <see cref="MinHeight"/> and <see cref="MaxHeight"/>; the stylesheet
    /// holds the frame to the window's room.</summary>
    [JSInvokable]
    public void OnPageResized(double height)
    {
        if (!double.IsFinite(height)) return;

        var next = (int)Math.Clamp(Math.Ceiling(height), MinHeight, MaxHeight);
        if (next == _height) return;

        _height = next;
        StateHasChanged();
    }

    /// <summary>The page's own title for the dialog; a blank one puts the manifest's back.</summary>
    [JSInvokable]
    public void OnPageTitled(string? title)
    {
        var next = string.IsNullOrWhiteSpace(title) ? Page.Title : title.Trim();
        if (next.Length > MaxTitleLength) next = next[..MaxTitleLength];
        if (next == _title) return;

        _title = next;
        StateHasChanged();
    }

    /// <summary>The page asked to close, as the header's X would.</summary>
    [JSInvokable]
    public Task OnPageClosedAsync() => OnClose.InvokeAsync();

    private async Task NotifyThemeAsync()
    {
        if (_module is null || _disposed) return;

        try { await _module.InvokeVoidAsync("notifyTheme", _frame); }
        catch (JSDisconnectedException) { }
    }

    public record DialogRequest(string PluginId, PluginPage Page, Action? OnClose) : BaseDialogRequest(OnClose);

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _subscriptions.Dispose();

        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _frame);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The window went first; nothing is left listening.
        }

        _self?.Dispose();
    }
}
