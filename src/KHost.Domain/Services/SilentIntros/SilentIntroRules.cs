using System.Globalization;
using System.Text.RegularExpressions;
using KHost.Domain.Services.Displays.LocalScreen;

namespace KHost.Domain.Services.SilentIntros;

/// <summary>Where a song whose start is silent should begin, and how that silence is read.</summary>
/// <remarks>Silence only: a quiet guitar is music and is never cut. The run-up kept before the first
/// words is the host's lead-in grace (<see cref="LeadInGrace"/>), or <see cref="DefaultRunUpSeconds"/>
/// with none set; a song whose words KHost cannot see (CD+G, video) keeps it before the music
/// instead, since its own title card is what fills that silence.</remarks>
public static partial class SilentIntroRules
{
    /// <summary>Bump when the reading changes, so songs measured the old way are measured again.</summary>
    public const int Version = 1;

    /// <summary>How much of the start is read. A song silent for all of it is left alone.</summary>
    public const int ReadSeconds = 180;

    /// <summary>Quieter than this counts as silence: below room noise, above a digital zero's hiss.</summary>
    public const int SilenceDecibels = -50;

    /// <summary>The run-up kept when the host has set no lead-in grace.</summary>
    public const double DefaultRunUpSeconds = 3;

    /// <summary>A cut shorter than this is not worth the jump.</summary>
    public const double MinimumCutSeconds = 5;

    // A first silence reported this close to zero is the song's start.
    private const double StartTolerance = 0.25;

    /// <summary>The first <see cref="ReadSeconds"/> of the room's mix, through ffmpeg's silence detector.</summary>
    public static IReadOnlyList<string> BuildArguments(IReadOnlyList<SongLevelsInput> inputs)
    {
        if (inputs.Count == 0) throw new ArgumentException("Nothing to read.", nameof(inputs));

        var arguments = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "info", "-threads", "1" };

        var (opened, mixed) = SongLevels.Mixed(inputs);
        arguments.AddRange(opened);

        var detect = FormattableString.Invariant($"silencedetect=noise={SilenceDecibels}dB:d=1");
        arguments.AddRange(mixed is null
            ? ["-map", "0:a:0", "-af", detect]
            : ["-filter_complex", $"{mixed},{detect}[o]", "-map", "[o]"]);

        arguments.AddRange(["-t", ReadSeconds.ToString(CultureInfo.InvariantCulture), "-f", "null", "-"]);
        return arguments;
    }

    /// <summary>Seconds of silence the song opens with, from ffmpeg's log: zero when its first silence
    /// comes later or never; null when it is silent for all of what was read.</summary>
    public static double? SoundStartsAt(string log)
    {
        var start = SilenceStart().Match(log);
        if (!start.Success) return 0;

        if (double.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture) > StartTolerance) return 0;

        var end = SilenceEnd().Match(log, start.Index);
        return end.Success ? double.Parse(end.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Where to open the song, in seconds; zero when the cut would be under
    /// <see cref="MinimumCutSeconds"/>.</summary>
    /// <param name="soundStartsAt">Seconds of silence the song opens with.</param>
    /// <param name="firstWordsAt">When the first words are shown, in the song's own time; null for a
    /// song whose words KHost cannot see.</param>
    /// <param name="graceSeconds">The host's lead-in grace; zero for none set.</param>
    public static double StartAt(double soundStartsAt, double? firstWordsAt, int graceSeconds)
    {
        var runUp = graceSeconds > 0 ? Math.Min(graceSeconds, LeadInGrace.MaxSeconds) : DefaultRunUpSeconds;

        // Never past the silence; never into the run-up before the first words (or, unseen, the music).
        var start = firstWordsAt is { } words
            ? Math.Min(soundStartsAt, words - runUp)
            : soundStartsAt - runUp;

        return start >= MinimumCutSeconds ? start : 0;
    }

    [GeneratedRegex(@"silence_start:\s*(-?[\d.]+)")]
    private static partial Regex SilenceStart();

    [GeneratedRegex(@"silence_end:\s*(-?[\d.]+)")]
    private static partial Regex SilenceEnd();
}
