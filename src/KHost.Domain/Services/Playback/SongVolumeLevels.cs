namespace KHost.Domain.Services.Playback;

/// <summary>How loud one file plays against its own level: remembered per file, set from the song
/// controls, and applied to the whole song after its voices are mixed.</summary>
/// <remarks>Host-only, so not in the published Common package.</remarks>
public static class SongVolumeLevels
{
    /// <summary>Silent.</summary>
    public const int Min = 0;

    /// <summary>Twice the file's own level; a limiter keeps a boost from clipping.</summary>
    public const int Max = 200;

    /// <summary>The file as it is. Where every file starts, and where the slider rests.</summary>
    public const int Default = 100;

    /// <summary>Held to <see cref="Min"/>-<see cref="Max"/>.</summary>
    public static int Clamp(int volume) => Math.Clamp(volume, Min, Max);
}
