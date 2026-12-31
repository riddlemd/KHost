using KHost.Domain.Services;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Interactions.Requests;
using KHost.Abstractions.Models;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Services;

public interface IDialogService
{
    event EventHandler<BaseDialogRequest> ShowRequested;

    /// <summary>A null item is a request to add: the dialog opens empty and titles itself so.</summary>
    Task RequestEditAsync(Media? item, Func<Media?, Task> onSave, Action? onCancel = null, Action? onClose = null);
    Task RequestEditAsync(KHostUser? item, Func<KHostUser?, Task> onSave, Action? onCancel = null, Action? onClose = null);
    Task RequestEditAsync(KHostUserGroup? item, Func<KHostUserGroup?, Task> onSave, Action? onCancel = null, Action? onClose = null);
    Task RequestEditAsync(Venue? item, Func<Venue?, Task> onSave, Action? onCancel = null, Action? onClose = null);
    Task RequestEditAsync(Tip? item, Func<Tip?, Task> onSave, Action? onCancel = null, Action? onClose = null);
    Task RequestEditAsync(ThemeDefinition? item, Func<ThemeDefinition?, Task> onSave, Action? onCancel = null, Action? onClose = null);

    /// <summary>Opens the confirmation and returns once it is shown, not answered: the answer
    /// arrives as <paramref name="onConfirm"/> or <paramref name="onCancel"/>.</summary>
    /// <param name="message">Markup, rendered as it is: put a name or title in through
    /// <see cref="DialogMarkup.Emphasis"/>, never raw.</param>
    Task ShowConfirmationAsync(string message, Func<Task> onConfirm, string title = "Confirm", string confirmText = "Confirm", Action? onCancel = null, Action? onClose = null);

    /// <summary>Confirms first when <paramref name="ask"/>, else runs <paramref name="action"/>
    /// straight away. What a venue's "prompt before removing" settings each answer.</summary>
    /// <param name="onCancel">Called when the host backs out, so a caller can tell the ask is over.</param>
    Task ConfirmIfAsync(bool ask, Func<Task> action, string message, string title = "Confirm", string confirmText = "Confirm", Action? onCancel = null);

    /// <summary>Offers the two ways out of a page holding edits, plus a third: closing it, staying.</summary>
    /// <remarks>A host who reached the crossroads by accident loses nothing.</remarks>
    /// <summary>Whether a console page is listening for dialogs: false while the window is still
    /// loading, or when its page has failed.</summary>
    bool HasConsole { get; }

    /// <summary>"Close KHost?": Close clears the queue and its songs, Restart opens KHost again with
    /// the queue as it was, and Cancel (also Esc and the X) keeps KHost open.</summary>
    Task ShowCloseKHostAsync(int singerCount, int songCount, Func<Task> onCloseKHost, Func<Task> onRestart, Action? onCancel = null);

    Task ShowUnsavedChangesAsync(Func<Task> onSave, Func<Task> onDiscard, string? message = null, Action? onStay = null);

    Task ShowSingerPerformanceHistoryAsync(Guid userId, Action? onClose = null);
    Task ShowLyricsAsync(string query, Action? onClose = null);

    /// <summary>Draws a table a plugin described; a plugin cannot ship markup of its own.</summary>
    Task ShowPluginTableAsync(ShowPluginTableRequest table, Action? onClose = null);

    /// <summary>Opens a plugin's own page (manifest <c>pages</c>) in a dialog; the page sizes, titles and closes it.</summary>
    /// <param name="pluginId">The plugin's id, as its page address names it.</param>
    /// <param name="page">The page, as <see cref="KHost.Domain.Services.Plugins.IPluginPageService.Find"/> gave it.</param>
    Task ShowPluginPageAsync(string pluginId, KHost.Abstractions.Models.Plugins.PluginPage page, Action? onClose = null);
    /// <summary>Keyboard shortcuts plus a short quick guide; not the About page.</summary>
    Task ShowHelpAsync(Action? onClose = null);

    /// <summary>The sound board: pads that play short clips on this computer only.</summary>
    Task ShowSoundBoardAsync(Action? onClose = null);

    /// <summary>Tonight's night log.</summary>
    Task ShowNightLogAsync(Action? onClose = null);

    /// <summary>"What's new": the release notes of every version in <paramref name="range"/>, read from GitHub.</summary>
    Task ShowWhatsNewAsync(KHost.UserInterface.Services.WhatsNew.WhatsNewRange range, Action? onClose = null);

    /// <summary>Mixer help (Beta): the music channel's moves for the song on now.</summary>
    Task ShowMixerHelpAsync(Guid mediaId, Guid performanceId, string songTitle, string artist, string singer, Action? onClose = null);

    /// <summary>Asks which singer in tonight's queue a queued song should go to; <paramref name="onPick"/>
    /// gets their id. The singer who has it now is left out.</summary>
    Task RequestMoveToSingerAsync(string songTitle, Guid fromSingerId, Func<SongMoveTarget, Task> onPick, Action? onClose = null);

    /// <summary>Tells the host playback needs a screen, offering to open the Screens dialog.</summary>
    Task ShowNoScreensAsync();

    /// <summary>Presents a failure in the host's own words, with its reference code.</summary>
    Task ShowErrorAsync(KHostException error, string title = "Something went wrong", Action? onRetry = null, Action? onClose = null);
    Task RequestEditAsync(Tip? item, Guid userId, Func<Tip?, Task> onSave, Action? onCancel = null, Action? onClose = null, bool showDate = true);
    Task RequestBulkEditAsync(IReadOnlyList<Media> items, Func<BulkEditMediaModel, Task> onSave, Action? onCancel = null, Action? onClose = null);

    /// <summary>Edits one turn, waiting or sung: the name it is announced under and the key,
    /// tempo and levels it is sung at.</summary>
    /// <param name="media">The song, for its title and its voices; null shows key and tempo only.</param>
    /// <param name="singerName">What a blank alias falls back to.</param>
    Task RequestEditPerformanceAsync(
        Performance performance, Media? media, string? singerName, Func<PerformanceEdit, Task> onSave,
        Action? onCancel = null, Action? onClose = null);

    /// <summary>Collects values a caller has no setting for.</summary>
    /// <remarks>See <see cref="TextPromptRequest"/>.</remarks>
    Task RequestTextPromptAsync(
        string title, string? message, IReadOnlyList<TextPromptField> fields,
        Func<IReadOnlyDictionary<string, string>, Task> onSubmit, Action? onCancel = null, Action? onClose = null);
}
