using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>"What's new in KHost": the release notes of every version an update brought, newest first,
/// read from GitHub as the dialog opens.</summary>
/// <remarks>Opened by itself on the first start after an update (<see cref="WhatsNewOpener"/>), from
/// the banner when a show was already on, and from About › What's new.</remarks>
public partial class WhatsNewDialog : IDisposable
{
    private const string _rootClassName = "kh-whats-new-dialog";

    [Parameter] public bool IsOpen { get; set; }

    [Parameter, EditorRequired] public WhatsNewRange Range { get; set; } = default!;

    [Parameter] public EventCallback OnClose { get; set; }

    [Inject] private IWhatsNew WhatsNew { get; set; } = default!;
    [Inject] private IExternalLinkService ExternalLinks { get; set; } = default!;
    [Inject] private ILogger<WhatsNewDialog> Logger { get; set; } = default!;

    private readonly CancellationTokenSource _closing = new();
    private IReadOnlyList<ReleaseNotes>? _releases;
    private Exception? _failed;

    private bool SpansVersions => Range.From is not null && (_releases?.Count ?? 0) > 1;

    private string Title => SpansVersions ? $"What's new since {Range.From}" : $"What's new in KHost {Range.To}";

    private string? SubTitle => SpansVersions
        ? $"{_releases!.Count} updates"
        : Range.From is { } from ? $"Updated from {from}" : null;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _releases = await WhatsNew.ReadAsync(Range, _closing.Token);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not read what's new in {Version}", Range.To);
            _failed = ex;
        }
    }

    private void Open(string url)
    {
        if (ReleaseNotesReader.IsWebAddress(url)) ExternalLinks.Open(url);
    }

    /// <summary>The newest release shown, else the version running.</summary>
    private void OpenOnGitHub()
        => Open(_releases is [var newest, ..] && newest.PageUrl.Length > 0
            ? newest.PageUrl
            : WhatsNew.ReleasePageUrl(Range.To));

    private Task CloseAsync() => OnClose.InvokeAsync();

    public void Dispose()
    {
        _closing.Cancel();
        _closing.Dispose();
    }

    public record DialogRequest : BaseDialogRequest
    {
        public DialogRequest(WhatsNewRange range, Action? onClose) : base(onClose) => Range = range;

        public WhatsNewRange Range { get; }
    }
}
