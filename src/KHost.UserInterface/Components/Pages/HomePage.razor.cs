using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.UserInterface.Components.Panels;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Pages;

public partial class HomePage : IAsyncDisposable
{
    [Inject] private ISingerQueueService QueueService { get; set; } = default!;
    [Inject] private IMediaService MediaService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<HomePage> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private bool _hasMedia;
    private bool _focusMediaSearchPending;

    private IJSObjectReference? _module;
    private IJSObjectReference? _handle;
    private MediaSearchPanel? _mediaSearchPanel;

    protected override async Task OnInitializedAsync()
    {
        _subscriptions.Add(Broker.Subscribe<SingerQueueChanged>(_ => InvokeAsync(StateHasChanged)));

        _hasMedia = await MediaService.HasAnyAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            try
            {
                _module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/panel-resize.js");

                _handle = await _module.InvokeAsync<IJSObjectReference>("init");
            }
            catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException)
            {
                // The page went away before the script arrived; there is nothing to resize.
            }
            catch (Exception ex)
            {
                // The dashboard works without it, at the panels' default sizes.
                Logger.LogWarning(ex, "Panel resizing is off: its script could not be loaded");
            }

            await InvokeAsync(StateHasChanged);
        }

        // The panel does not exist until the render that the add put SelectedUser onto. Checked
        // every render, not just the first, since it may already have existed for an earlier singer.
        if (_focusMediaSearchPending && _mediaSearchPanel is not null)
        {
            _focusMediaSearchPending = false;
            await _mediaSearchPanel.FocusQueryAsync();
        }
    }

    private void OnSingerAdded() => _focusMediaSearchPending = true;

    public async ValueTask DisposeAsync()
    {
        _subscriptions.Dispose();

        try
        {
            if (_handle is not null)
            {
                await _handle.InvokeVoidAsync("dispose");
                await _handle.DisposeAsync();
            }
            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch
        {
        }
    }
}
