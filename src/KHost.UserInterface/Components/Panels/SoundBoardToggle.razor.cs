using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>Opens the sound board from the Now Playing header, beside the colour-blind toggle.</summary>
public partial class SoundBoardToggle
{
    private const string IconName = "grid-3x3-gap";

    [Inject] private IDialogService DialogService { get; set; } = default!;

    private Task OpenAsync() => DialogService.ShowSoundBoardAsync();
}
