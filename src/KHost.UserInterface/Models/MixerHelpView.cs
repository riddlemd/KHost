using System.Globalization;
using KHost.Domain.Services.MixerHelp;

namespace KHost.UserInterface.Models;

/// <summary>One knob in the mixer help dialog, as drawn.</summary>
/// <param name="Name">"Gain", "Low", "Mid", "High".</param>
/// <param name="Range">What it covers: "trim", "under 250 Hz"…</param>
/// <param name="Value">The turn as a figure: "−3", "+2", "0".</param>
/// <param name="Say">The turn in words: "Down 3", "Up 2", "Leave".</param>
/// <param name="Why">"3.1 dB more than typical".</param>
/// <param name="Move">The signed turn in whole dB; 0 = leave.</param>
public sealed record MixerKnob(string Name, string Range, string Value, string Say, string Why, int Move)
{
    /// <summary>How far the pointer turns from straight up, in degrees: ±135 at 6 dB or more.</summary>
    public double Angle => Math.Clamp(Move, -6, 6) / 6.0 * 135;
}

/// <summary>The words and figures the mixer help dialog shows for a song's advice.</summary>
public static class MixerHelpView
{
    public static IReadOnlyList<MixerKnob> Knobs(MixerAdvice advice) =>
    [
        new("Gain", "trim", Figure(advice.Gain.Move), Say(advice.Gain.Move), GainWhy(advice), advice.Gain.Move),
        Band("Low", $"under {MixerHelpRules.LowMidSplit} Hz", advice.Low),
        Band("Mid", $"{MixerHelpRules.LowMidSplit} Hz–{MixerHelpRules.MidHighSplit / 1000} kHz", advice.Mid),
        Band("High", $"over {MixerHelpRules.MidHighSplit / 1000} kHz", advice.High),
    ];

    /// <summary>The footer: the track's loudness and what the gain is compared with.</summary>
    public static string Footer(MixerAdvice advice)
    {
        var track = $"Music track {Decibels(advice.Tone.Lufs)} LUFS";

        return advice.Baseline switch
        {
            MixerBaseline.Tonight =>
                $"{track} · tonight {Decibels(advice.BaselineLufs!.Value)} LUFS over {Songs(advice.BaselineSongs)}",
            MixerBaseline.Library =>
                $"{track} · your songs {Decibels(advice.BaselineLufs!.Value)} LUFS over {Songs(advice.BaselineSongs)}",
            _ => $"{track} · no other song measured yet",
        };
    }

    /// <summary>The button's hover text.</summary>
    public static string ButtonTitle(MixerAdvice? advice)
        => advice?.NeedsMove == true ? "Mixer help for the music channel: this song needs a move" : "Mixer help for the music channel";

    private static MixerKnob Band(string name, string range, KnobAdvice knob)
    {
        var why = Math.Abs(knob.Offset) < 0.5
            ? "about typical"
            : $"{Decibels(Math.Abs(knob.Offset))} dB {(knob.Offset > 0 ? "more" : "less")} than typical";

        return new MixerKnob(name, range, Figure(knob.Move), Say(knob.Move), why, knob.Move);
    }

    private static string GainWhy(MixerAdvice advice)
    {
        var against = advice.Baseline switch
        {
            MixerBaseline.Tonight => "tonight",
            MixerBaseline.Library => "your songs",
            _ => null,
        };

        if (against is null) return "nothing to compare with yet";

        var offset = advice.Gain.Offset;
        return Math.Abs(offset) < 0.5
            ? $"about the same as {against}"
            : $"{Decibels(Math.Abs(offset))} dB {(offset > 0 ? "louder" : "quieter")} than {against}";
    }

    private static string Figure(int move) => move switch
    {
        > 0 => $"+{move}",
        < 0 => $"−{-move}",
        _ => "0",
    };

    private static string Say(int move) => move switch
    {
        > 0 => $"Up {move}",
        < 0 => $"Down {-move}",
        _ => "Leave",
    };

    private static string Songs(int count) => count == 1 ? "1 song" : $"{count} songs";

    /// <summary>One decimal, with a real minus sign.</summary>
    private static string Decibels(double value)
        => value.ToString("0.0", CultureInfo.InvariantCulture).Replace('-', '−');
}
