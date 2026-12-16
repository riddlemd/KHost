using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Playback", "Lyrics" and "Word filter" sections (Songs &amp; music
/// area): how a song stops, its backing level, and its words on this room's screen.</summary>
public partial class EditVenuePlayback
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [CascadingParameter] public EditContext? EditContext { get; set; }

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
