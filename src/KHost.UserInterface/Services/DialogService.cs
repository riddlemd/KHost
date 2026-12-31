using KHost.Domain.Services;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Interactions.Requests;
using KHost.Abstractions.Models;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Services;

public class DialogService : IDialogService
{
    private readonly ILogger<DialogService> _logger;
    private readonly IDisplaySwitcher _displays;

    public event EventHandler<BaseDialogRequest>? ShowRequested;

    public DialogService(ILogger<DialogService> logger, IDisplaySwitcher displays)
    {
        _logger = logger;
        _displays = displays;
    }

    public Task ShowConfirmationAsync(
        string message,
        Func<Task> onConfirm,
        string title = "Confirm",
        string confirmText = "Confirm",
        Action? onCancel = null,
        Action? onClose = null)
    {
        var request = new ConfirmationDialog.DialogRequest(title, message, confirmText, onConfirm, onCancel, onClose);
        _logger.LogDebug("Dialog requested: {DialogType} title={Title}", nameof(ConfirmationDialog), title);
        Show(request, onClose ?? onCancel);

        return Task.CompletedTask;
    }

    public Task ConfirmIfAsync(bool ask, Func<Task> action, string message, string title = "Confirm", string confirmText = "Confirm", Action? onCancel = null)
        => ask ? ShowConfirmationAsync(message, action, title, confirmText, onCancel) : action();

    public Task ShowSingerPerformanceHistoryAsync(Guid userId, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType} userId={UserId}", nameof(SingerPerformanceHistoryDialog), userId);
        Show(new SingerPerformanceHistoryDialog.DialogRequest(userId, onClose), onClose);

        return Task.CompletedTask;
    }

    public async Task RequestEditAsync(Media? item, Func<Media?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        => await RequestEditAsync<EditMediaDialog.DialogRequest, Media>(item, onSave, onCancel, onClose);

    public async Task RequestEditAsync(KHostUser? item, Func<KHostUser?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        => await RequestEditAsync<EditUserDialog.DialogRequest, KHostUser>(item, onSave, onCancel, onClose);

    public async Task RequestEditAsync(KHostUserGroup? item, Func<KHostUserGroup?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        => await RequestEditAsync<EditUserGroupDialog.DialogRequest, KHostUserGroup>(item, onSave, onCancel, onClose);

    public async Task RequestEditAsync(Venue? item, Func<Venue?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        => await RequestEditAsync<EditVenueDialog.DialogRequest, Venue>(item, onSave, onCancel, onClose);

    public async Task RequestEditAsync(Tip? item, Func<Tip?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        => await RequestEditAsync<EditTipDialog.DialogRequest, Tip>(item, onSave, onCancel, onClose);

    public async Task RequestEditAsync(ThemeDefinition? item, Func<ThemeDefinition?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        => await RequestEditAsync<EditThemeDialog.DialogRequest, ThemeDefinition>(item, onSave, onCancel, onClose);

    public Task RequestEditAsync(Tip? item, Guid userId, Func<Tip?, Task> onSave, Action? onCancel = null, Action? onClose = null, bool showDate = true)
    {
        var request = new EditTipDialog.DialogRequest(item, userId, onSave, onCancel, onClose, showDate);
        _logger.LogDebug("Dialog requested: {DialogType} userId={UserId}", nameof(EditTipDialog), userId);
        Show(request, onClose ?? onCancel);
        return Task.CompletedTask;
    }

    public Task RequestBulkEditAsync(IReadOnlyList<Media> items, Func<BulkEditMediaModel, Task> onSave, Action? onCancel = null, Action? onClose = null)
    {
        var request = new BulkEditMediaDialog.DialogRequest(items, onSave, onCancel, onClose);
        _logger.LogDebug("Dialog requested: {DialogType} count={Count}", nameof(BulkEditMediaDialog), items.Count);
        Show(request, onClose ?? onCancel);
        return Task.CompletedTask;
    }

    public Task ShowLyricsAsync(string query, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType} query={Query}", nameof(ShowLyricsDialog), query);
        Show(new ShowLyricsDialog.DialogRequest(query, onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowHelpAsync(Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType}", nameof(HelpDialog));
        Show(new HelpDialog.DialogRequest(onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowNightLogAsync(Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType}", nameof(NightLogDialog));
        Show(new NightLogDialog.DialogRequest(onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowWhatsNewAsync(WhatsNew.WhatsNewRange range, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType} {From}..{To}", nameof(WhatsNewDialog), range.From, range.To);
        Show(new WhatsNewDialog.DialogRequest(range, onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowSoundBoardAsync(Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType}", nameof(SoundBoardDialog));
        Show(new SoundBoardDialog.DialogRequest(onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowMixerHelpAsync(Guid mediaId, Guid performanceId, string songTitle, string artist, string singer, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType}", nameof(MixerHelpDialog));
        Show(new MixerHelpDialog.DialogRequest(mediaId, performanceId, songTitle, artist, singer, onClose), onClose);

        return Task.CompletedTask;
    }

    public Task RequestMoveToSingerAsync(string songTitle, Guid fromSingerId, Func<SongMoveTarget, Task> onPick, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType}", nameof(MoveToSingerDialog));
        Show(new MoveToSingerDialog.DialogRequest(songTitle, fromSingerId, onPick, onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowPluginTableAsync(ShowPluginTableRequest table, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType} title={Title}", nameof(PluginTableDialog), table.Title);
        Show(new PluginTableDialog.DialogRequest(table, onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowPluginPageAsync(string pluginId, KHost.Abstractions.Models.Plugins.PluginPage page, Action? onClose = null)
    {
        _logger.LogDebug("Dialog requested: {DialogType} plugin={PluginId} page={PageKey}", nameof(PluginPageDialog), pluginId, page.Key);
        Show(new PluginPageDialog.DialogRequest(pluginId, page, onClose), onClose);

        return Task.CompletedTask;
    }

    public Task ShowErrorAsync(
        KHostException error,
        string title = "Something went wrong",
        Action? onRetry = null,
        Action? onClose = null)
    {
        // The stack trace is for the collapsed section, so it never reaches the host unless asked.
        var request = new ErrorDialog.DialogRequest(error, title, error.ToString(), onRetry, onClose);

        _logger.LogError(error, "Error shown to the host: {Reference}", error.ReferenceCode);
        Show(request, onClose);

        return Task.CompletedTask;
    }

    public bool HasConsole => ShowRequested is not null;

    public Task ShowCloseKHostAsync(int singerCount, int songCount, Func<Task> onCloseKHost, Func<Task> onRestart, Action? onCancel = null)
    {
        var request = new CloseKHostDialog.DialogRequest(singerCount, songCount, onCloseKHost, onRestart, onCancel);
        _logger.LogDebug("Dialog requested: {DialogType}", nameof(CloseKHostDialog));
        Show(request, onCancel);

        return Task.CompletedTask;
    }

    public Task ShowUnsavedChangesAsync(
        Func<Task> onSave,
        Func<Task> onDiscard,
        string? message = null,
        Action? onStay = null)
    {
        var request = new UnsavedChangesDialog.DialogRequest(
            message ?? "You have changes that have not been saved yet.", onSave, onDiscard, onStay);

        _logger.LogDebug("Dialog requested: {DialogType}", nameof(UnsavedChangesDialog));
        Show(request, onStay);

        return Task.CompletedTask;
    }

    public Task RequestTextPromptAsync(
        string title, string? message, IReadOnlyList<TextPromptField> fields,
        Func<IReadOnlyDictionary<string, string>, Task> onSubmit, Action? onCancel = null, Action? onClose = null)
    {
        var request = new TextPromptDialog.DialogRequest(title, message, fields, onSubmit, onCancel, onClose);
        _logger.LogDebug("Dialog requested: {DialogType} title={Title}", nameof(TextPromptDialog), title);
        Show(request, onClose ?? onCancel);

        return Task.CompletedTask;
    }

    public Task RequestEditPerformanceAsync(
        Performance performance, Media? media, string? singerName, Func<PerformanceEdit, Task> onSave,
        Action? onCancel = null, Action? onClose = null)
    {
        var request = new EditPerformanceDialog.DialogRequest(performance, media, singerName, onSave, onCancel, onClose);
        _logger.LogDebug("Dialog requested: {DialogType} performance={PerformanceId}",
            nameof(EditPerformanceDialog), performance.Id);
        Show(request, onClose ?? onCancel);

        return Task.CompletedTask;
    }

    /// <remarks>Confirming does what picking Local Display off the Display menu does, so there is
    /// one way a screen opens and the provider's refusal of a second one covers both.</remarks>
    public Task ShowNoScreensAsync()
        => ShowConfirmationAsync(
            "Playback needs a screen for audio and video output.",
            onConfirm: _displays.OpenLocalScreenAsync,
            title: "No screens connected",
            confirmText: "Launch Screen");

    private Task RequestEditAsync<TRequest, TInput>(TInput? item, Func<TInput?, Task> onSave, Action? onCancel = null, Action? onClose = null)
        where TInput : class
        where TRequest : EditDialogRequest<TInput>
    {
        if (Activator.CreateInstance(typeof(TRequest), item, onSave, onCancel, onClose) is not TRequest output)
        {
            _logger.LogWarning("Dialog request construction failed for {RequestType}", typeof(TRequest).Name);
            return Task.CompletedTask;
        }

        _logger.LogDebug("Dialog requested: {DialogType}", typeof(TRequest).Name);
        Show(output, onClose ?? onCancel);

        return Task.CompletedTask;
    }

    /// <summary>Fires the request at whatever console is listening. With no subscriber the event
    /// is a silent no-op, and a caller awaiting the dialog's answer through
    /// <see cref="Abstractions.Interactions.IInteractionDispatcher"/> would hang forever, so this
    /// completes the request the same way a dismissed one does instead.</summary>
    private void Show(BaseDialogRequest request, Action? onUnshown)
    {
        if (ShowRequested is null)
        {
            _logger.LogWarning("No console is open to show {DialogType}; completing without an answer", request.GetType().Name);
            onUnshown?.Invoke();
            return;
        }

        ShowRequested.Invoke(this, request);
    }
}
