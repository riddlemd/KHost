using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services.Hosts;
using System.Text.Json.Nodes;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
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

    private readonly ScreenPreviewFrame<EditVenueNextSinger> _preview = new();
    private EditContext? _watched;
    private string _backdrop = "dark";

    private string PreviewSrc => ScreenPreviewFrame.SourceFor(Services);

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(EditContext, _watched)) return;

        if (_watched is not null) _watched.OnFieldChanged -= OnFieldChanged;
        _watched = EditContext;
        if (_watched is not null) _watched.OnFieldChanged += OnFieldChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (firstRender && await _preview.AttachAsync(JS, this, nameof(OnPreviewPostAsync)))
            {
                await _preview.PostAsync(new JsonObject { ["khostPreview"] = "moment", ["moment"] = "between" });
                await SendBackdropAsync();
            }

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

    private Task SendBackdropAsync()
        => _preview.PostAsync(new JsonObject { ["khostPreview"] = "backdrop", ["backdrop"] = _backdrop });

    /// <summary>Sends the preview whatever changed since it was last sent.</summary>
    private Task SyncPreviewAsync() => _preview.SyncAsync(Model, Services.GetService<IHostsService>()?.Selected?.Name);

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
        if (_watched is not null)
            _watched.OnFieldChanged -= OnFieldChanged;

        await _preview.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
