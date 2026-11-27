namespace KHost.Abstractions.Models;

/// <summary>What a screen shows of where the song's words are, on top of the words themselves.</summary>
/// <remarks>Off is the zero value, so a venue that never chose looks as it always did. A venue's
/// saved settings hold this by number, so the values keep their order; a new choice is appended,
/// never inserted.</remarks>
public enum LyricProgress
{
    /// <summary>The words alone.</summary>
    Off = 0,

    /// <summary>Nothing while the words run; once the last word is sung, a box saying the rest is
    /// outro, counting down to the end of the song.</summary>
    Outro = 1,

    /// <summary>Who sings where across the whole song, one bar per singer with the playhead on it,
    /// as the console draws it; the stretch after the last word is marked as the outro.</summary>
    Bars = 2,
}
