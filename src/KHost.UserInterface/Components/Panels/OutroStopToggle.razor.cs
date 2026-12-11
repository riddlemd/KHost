using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The App Setting "Stop after the last lyric", one click from the break music controls:
/// on brings back the last seconds used (5 s if none ever were), off sets it to Off.</summary>
/// <remarks>Read from the settings at every render, so it never disagrees with the App Settings page.
/// Switching it on mid-song applies to that song's outro too (the playback service reads its words).</remarks>
public partial class OutroStopToggle
{
    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;

    private bool _saving;

    private static string Title(bool on, int seconds) => on
        ? $"Stop after the last lyric: on, {seconds} s — click to turn off"
        : $"Stop after the last lyric: off — click to turn on ({seconds} s)";

    private async Task ToggleAsync(bool on)
    {
        _saving = true;
        try
        {
            // These keys alone: the whole snapshot would pin every default into the overlay.
            await AppSettings.SaveOutroStopAsync(on);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Flash.Show("Stop after the last lyric could not be saved.", FlashType.Warning);
        }
        finally
        {
            _saving = false;
        }
    }
}
