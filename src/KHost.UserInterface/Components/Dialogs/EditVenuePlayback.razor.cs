using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Playback", "Lyrics" and "Word filter" sections (Songs &amp; music
/// area): how a song stops, its backing level, and its words on this room's screen (offset, lead-ins).</summary>
public partial class EditVenuePlayback : IDisposable
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [CascadingParameter] public EditContext? EditContext { get; set; }

    // Starts folded with every dialog: the component is built anew each time Edit Venue opens.
    private bool _wordsOpen;
    private EditContext? _watched;

    private string WordCountText => Model.LyricWordReplacements.Count switch
    {
        0 => "none",
        1 => "1 word",
        var n => $"{n} words",
    };

    private void ToggleWords() => _wordsOpen = !_wordsOpen;

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(_watched, EditContext)) return;

        if (_watched is not null) _watched.OnValidationStateChanged -= OpenOnWordError;
        _watched = EditContext;
        if (_watched is not null) _watched.OnValidationStateChanged += OpenOnWordError;
    }

    // A refused row must be in sight to be fixed, so a save it blocks unfolds the list.
    private void OpenOnWordError(object? sender, ValidationStateChangedEventArgs e)
    {
        if (_wordsOpen || _watched is null) return;
        if (!_watched.GetValidationMessages(new FieldIdentifier(Model, nameof(EditVenueModel.LyricWordReplacements))).Any()) return;

        _wordsOpen = true;
        StateHasChanged();
    }

    public void Dispose()
    {
        if (_watched is not null) _watched.OnValidationStateChanged -= OpenOnWordError;
    }

    private void SetStopFade(double seconds)
    {
        Model.StopFadeSeconds = seconds;
        EditContext.NotifyChanged(nameof(EditVenueModel.StopFadeSeconds));
    }

    private void SetOutroStop(int seconds)
    {
        Model.OutroStopSeconds = seconds;
        EditContext.NotifyChanged(nameof(EditVenueModel.OutroStopSeconds));
    }

    private static string OutroStopLabel(int seconds)
        => seconds == 0 ? "Off" : seconds == 1 ? "1 second after" : $"{seconds} seconds after";

    private static string LeadInGraceLabel(int seconds) => seconds == 0 ? "Off" : $"{seconds} seconds";

    private static string SecondsLabel(int seconds) => seconds == 1 ? "1 second" : $"{seconds} seconds";

    private static string StopFadeLabel(double seconds)
        => seconds == 0 ? "No fade" : seconds == 1 ? "1 second" : $"{seconds:0.#} seconds";

    /// <summary>What a blank replacement shows for <paramref name="word"/>: one mask per letter, or
    /// four for a row with no word yet.</summary>
    private static string MaskFor(string word)
        => new(LyricWordFilter.Mask, Math.Max(word.Trim().Trim('*').Length, 4));

    private void AddWord()
    {
        Model.LyricWordReplacements.Add(new LyricWordReplacement());
        EditContext.NotifyChanged(nameof(EditVenueModel.LyricWordReplacements));
    }

    private void RemoveWord(int index)
    {
        Model.LyricWordReplacements.RemoveAt(index);
        EditContext.NotifyChanged(nameof(EditVenueModel.LyricWordReplacements));
    }

    /// <summary>Back to KHost's own list; saved unchanged, the venue follows it as it grows.</summary>
    private void RestoreBuiltIn()
    {
        Model.LyricWordReplacements = LyricWordFilter.BuiltIn();
        EditContext.NotifyChanged(nameof(EditVenueModel.LyricWordReplacements));
    }
}
