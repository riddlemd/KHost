using KHost.Domain.Services.BreakMusic;

namespace KHost.UserInterface.Models;

/// <summary>The App Settings choices for what a singer's song does to break music.</summary>
public static class BreakMusicDuringSongChoices
{
    public static readonly IReadOnlyList<BreakMusicDuringSong> Choices = Enum.GetValues<BreakMusicDuringSong>();

    public static string Label(BreakMusicDuringSong choice) => choice switch
    {
        BreakMusicDuringSong.NewTrack => "Stop it, then play a new track",
        BreakMusicDuringSong.KeepPlayingSilent => "Keep it playing, silent",
        _ => "Stop it, then carry on with the same track",
    };
}
