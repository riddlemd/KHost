using System.Globalization;
using System.Text.RegularExpressions;
using KHost.Domain.Services.Displays.LocalScreen;

namespace KHost.Domain.Services.MixerHelp;

/// <summary>A song's music track as the room hears it: overall loudness and three mixer bands.</summary>
/// <param name="Lufs">Integrated loudness (EBU R128).</param>
/// <param name="Low">RMS level under 250 Hz, in dB.</param>
/// <param name="Mid">RMS level from 250 Hz to 4 kHz, in dB.</param>
/// <param name="High">RMS level over 4 kHz, in dB.</param>
public sealed record SongTone(double Lufs, double Low, double Mid, double High);

/// <summary>One knob's suggestion.</summary>
/// <param name="Move">Whole dB to turn it, signed as the turn (-3 = down 3); 0 = leave it.</param>
/// <param name="Offset">How far the track is from the reference, in dB (+ = more than it).</param>
public sealed record KnobAdvice(int Move, double Offset);

/// <summary>What the loudness is compared with.</summary>
public enum MixerBaseline
{
    /// <summary>Nothing else measured yet: the gain is left alone.</summary>
    None,

    /// <summary>Songs played tonight.</summary>
    Tonight,

    /// <summary>Every song measured so far, before tonight's first.</summary>
    Library,
}

/// <summary>The music channel moves for one song.</summary>
/// <param name="BaselineLufs">The loudness the gain evens towards; null with <see cref="MixerBaseline.None"/>.</param>
/// <param name="BaselineSongs">How many songs that average is over.</param>
public sealed record MixerAdvice(
    SongTone Tone,
    MixerBaseline Baseline,
    double? BaselineLufs,
    int BaselineSongs,
    KnobAdvice Gain,
    KnobAdvice Low,
    KnobAdvice Mid,
    KnobAdvice High)
{
    /// <summary>Whether any knob should move.</summary>
    public bool NeedsMove => Gain.Move != 0 || Low.Move != 0 || Mid.Move != 0 || High.Move != 0;
}

/// <summary>How a song is measured and what it says to do at the mixer (Beta: mixer help).</summary>
/// <remarks>Measured over the whole track; the bands are judged against the track's own loudness, so a
/// loud song isn't called bright just for being loud. Bump <see cref="Version"/> on any change to
/// the measurement, so kept measurements are taken again.</remarks>
public static class MixerHelpRules
{
    public const int Version = 1;

    /// <summary>Where the bands split, in Hz.</summary>
    public const int LowMidSplit = 250;
    public const int MidHighSplit = 4000;

    /// <summary>A band closer than this to typical is left alone: smaller moves aren't worth a hand on the desk.</summary>
    public const double BandDeadband = 2.0;

    /// <summary>The gain is left alone within this of the baseline.</summary>
    public const double GainDeadband = 1.0;

    /// <summary>Each band's typical level against the track's loudness, in dB: the mean over 32 karaoke
    /// tracks (KaraFun with the lead vocal off, and YouTube karaoke videos).</summary>
    public const double TypicalLow = -4.8;
    public const double TypicalMid = -8.7;
    public const double TypicalHigh = -19.6;

    public static MixerAdvice Advise(SongTone tone, MixerBaseline baseline, double? baselineLufs, int baselineSongs)
    {
        var gainOffset = baselineLufs is { } average ? tone.Lufs - average : 0;

        return new MixerAdvice(
            tone,
            baselineLufs is null ? MixerBaseline.None : baseline,
            baselineLufs,
            baselineLufs is null ? 0 : baselineSongs,
            Knob(gainOffset, GainDeadband),
            Knob(tone.Low - tone.Lufs - TypicalLow, BandDeadband),
            Knob(tone.Mid - tone.Lufs - TypicalMid, BandDeadband),
            Knob(tone.High - tone.Lufs - TypicalHigh, BandDeadband));
    }

    /// <summary>The turn that undoes <paramref name="offset"/>, in whole dB, or 0 inside the deadband.</summary>
    internal static KnobAdvice Knob(double offset, double deadband)
    {
        var rounded = Math.Round(offset, 1, MidpointRounding.AwayFromZero);
        var move = Math.Abs(rounded) < deadband ? 0 : -(int)Math.Round(rounded, MidpointRounding.AwayFromZero);

        return new KnobAdvice(move, rounded);
    }

    /// <summary>ffmpeg's arguments to measure the inputs, mixed as the room hears them, in one pass.</summary>
    /// <remarks>One thread and no output: it runs beside the song's own encode.</remarks>
    public static IReadOnlyList<string> BuildArguments(IReadOnlyList<SongLevelsInput> inputs)
    {
        if (inputs.Count == 0) throw new ArgumentException("Nothing to measure.", nameof(inputs));

        var arguments = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "info", "-threads", "1" };

        foreach (var input in inputs) arguments.AddRange(["-vn", "-i", input.Input]);

        string mix;
        if (inputs.Count == 1 && inputs[0].Volume >= 100)
        {
            mix = "[0:a:0]";
        }
        else
        {
            // normalize=0, as the host's own mix: amix otherwise divides by the input count.
            var stages = inputs.Select((input, index) => FormattableString.Invariant(
                $"[{index}:a:0]volume={input.Volume / 100.0:F3}[s{index}];"));
            var labels = string.Concat(inputs.Select((_, index) => $"[s{index}]"));
            mix = string.Concat(stages) + FormattableString.Invariant($"{labels}amix=inputs={inputs.Count}:normalize=0,");
        }

        // Each filter twice: a 24 dB/octave edge, so a band isn't mostly its neighbour's spill.
        const string Stats = "astats=measure_perchannel=none:measure_overall=RMS_level";
        var low = FormattableString.Invariant($"lowpass=f={LowMidSplit},lowpass=f={LowMidSplit}");
        var mid = FormattableString.Invariant(
            $"highpass=f={LowMidSplit},highpass=f={LowMidSplit},lowpass=f={MidHighSplit},lowpass=f={MidHighSplit}");
        var high = FormattableString.Invariant($"highpass=f={MidHighSplit},highpass=f={MidHighSplit}");

        arguments.AddRange([
            "-filter_complex",
            $"{mix}asplit=4[a][b][c][d];[a]ebur128=framelog=quiet[oa];[b]{low},{Stats}[ob];[c]{mid},{Stats}[oc];[d]{high},{Stats}[od]",
            "-map", "[oa]", "-map", "[ob]", "-map", "[oc]", "-map", "[od]",
            "-f", "null", "-",
        ]);

        return arguments;
    }

    private static readonly Regex Integrated = new(@"^\s*I:\s+(-?[\d.]+|-inf) LUFS", RegexOptions.Multiline);
    private static readonly Regex BandRms = new(@"\[Parsed_astats_(\d+) @ [^\]]+\] RMS level dB: (-?[\d.]+|-?inf)");

    /// <summary>Reads the tone from ffmpeg's log; null when it doesn't hold all four figures or the
    /// track is silent.</summary>
    /// <remarks>The three band summaries come out in any order; their filter numbers follow the graph,
    /// so sorted they are low, mid, high.</remarks>
    public static SongTone? Parse(string log)
    {
        var lufs = Integrated.Matches(log).LastOrDefault();
        var bands = BandRms.Matches(log)
            .Select(m => (Index: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Value: m.Groups[2].Value))
            .DistinctBy(b => b.Index)
            .OrderBy(b => b.Index)
            .ToList();

        if (lufs is null || bands.Count != 3) return null;
        if (!TryNumber(lufs.Groups[1].Value, out var integrated)) return null;

        var levels = new double[3];
        for (var i = 0; i < 3; i++)
            if (!TryNumber(bands[i].Value, out levels[i])) return null;

        return new SongTone(integrated, levels[0], levels[1], levels[2]);
    }

    private static bool TryNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}
