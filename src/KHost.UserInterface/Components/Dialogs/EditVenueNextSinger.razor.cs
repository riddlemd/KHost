using System.Text.Json.Nodes;
using KHost.Domain.Services;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Up next" card section: what the card is drawn over, how it is drawn,
/// and a preview of it. Its colours stay with the rest of the screen's, under Screen colours.</summary>
/// <remarks>The preview is the screen's own page between singers, fed the same messages as the
/// Screen layout preview, so the card looks exactly as the screen will draw it. A backdrop choice
/// swaps the picture behind it for white, black or a black-and-white photo, to judge contrast.</remarks>
public partial class EditVenueNextSinger : IAsyncDisposable
{
    private const string RootClass = "kh-venue-next-singer";

    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;
    [CascadingParameter] public EditContext? EditContext { get; set; }

    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;
    [Inject] private ILogger<EditVenueNextSinger> Logger { get; set; } = default!;

    /// <summary>What the preview can show behind the card, as the page names it, with its label.</summary>
    internal static readonly IReadOnlyList<(string Key, string Label)> Backdrops =
    [
        ("dark", "Dark"),
        ("white", "White"),
        ("black", "Black"),
        ("photo", "Black-and-white photo"),
    ];

    private ElementReference _frameRef;
    private IJSObjectReference? _module;
    private DotNetObjectReference<EditVenueNextSinger>? _self;
    private EditContext? _watched;
    private readonly Dictionary<string, string> _sent = [];
    private string _backdrop = "dark";
    private bool _disposed;

    /// <inheritdoc cref="EditVenueScreenLayout"/>
    private string PreviewSrc =>
        Services.GetService<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>()?.CurrentValue.BaseAddress is { Length: > 0 } address
            ? $"{address.TrimEnd('/')}{ScreenPreviewEndpoints.Path}"
            : ScreenPreviewEndpoints.Path;

    private string? LogoUrl => Model.BrandingImageMediaId is { } id ? MediaImageEndpoints.PathFor(id) : null;

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(EditContext, _watched)) return;

        if (_watched is not null) _watched.OnFieldChanged -= OnFieldChanged;
        _watched = EditContext;
        if (_watched is not null) _watched.OnFieldChanged += OnFieldChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        try
        {
            var module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/screen-preview.js");
            if (module is null) return;

            // Closed while the script loaded: nothing to hook up.
            if (_disposed)
            {
                await module.DisposeAsync();
                return;
            }

            _module = module;
            _self = DotNetObjectReference.Create(this);
            await _module.InvokeVoidAsync("attach", _frameRef, _self, nameof(OnPreviewPostAsync));
            await _module.InvokeVoidAsync("post", _frameRef, new JsonObject { ["khostPreview"] = "moment", ["moment"] = "between" });
            await SendBackdropAsync();
            await SyncPreviewAsync();
        }
        catch (JSDisconnectedException)
        {
            // Closed before the preview could be drawn.
        }
    }

    /// <summary>The page posts drags and measurements back; this preview has no use for them.</summary>
    [JSInvokable]
    public Task OnPreviewPostAsync(EditVenueScreenLayout.ScreenPreviewPost post) => Task.CompletedTask;

    private async Task PickBackdropAsync(string key)
    {
        _backdrop = key;
        await SendBackdropAsync();
    }

    private async Task ApplyPresetAsync(NextSingerCardPreset preset)
    {
        preset.ApplyTo(Model);
        await SyncPreviewAsync();

        // The Screen layout preview draws the card too.
        EditContext.NotifyChanged(nameof(EditVenueModel.NextSingerPanelOpacity));
    }

    private async Task SendBackdropAsync()
    {
        if (_module is null || _disposed) return;
        await _module.InvokeVoidAsync("post", _frameRef, new JsonObject { ["khostPreview"] = "backdrop", ["backdrop"] = _backdrop });
    }

    /// <summary>Sends the preview whatever changed since it was last sent.</summary>
    private async Task SyncPreviewAsync()
    {
        if (_module is null || _disposed) return;

        var changed = new JsonArray();
        foreach (var message in ScreenPreviewMessages.Build(Model, LogoUrl))
        {
            var key = ScreenPreviewMessages.KeyOf(message);
            var json = message.ToJsonString();
            if (_sent.TryGetValue(key, out var last) && last == json) continue;

            _sent[key] = json;
            changed.Add(message);
        }

        if (changed.Count > 0)
            await _module.InvokeVoidAsync("post", _frameRef, new JsonObject { ["khostPreview"] = "messages", ["messages"] = changed });
    }

    private void OnFieldChanged(object? sender, FieldChangedEventArgs e) => InvokeAsync(async () =>
    {
        try
        {
            await SyncPreviewAsync();
        }
        catch (JSDisconnectedException)
        {
            // Closed meanwhile; nothing to redraw.
        }
    }).LogFailures(Logger);

    public async ValueTask DisposeAsync()
    {
        _disposed = true;

        if (_watched is not null)
            _watched.OnFieldChanged -= OnFieldChanged;

        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _frameRef);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The window went first; nothing is left to stop.
        }

        _self?.Dispose();
        GC.SuppressFinalize(this);
    }
}
