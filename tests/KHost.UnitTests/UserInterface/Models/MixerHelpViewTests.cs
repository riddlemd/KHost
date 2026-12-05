using KHost.Domain.Services.MixerHelp;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>The words on each knob: the turn as a figure and in words, and why.</summary>
public class MixerHelpViewTests
{
    private static MixerAdvice Advice(MixerBaseline baseline = MixerBaseline.Tonight, double? average = -13.2, int songs = 6)
        => new(new SongTone(-8.5, 0, 0, 0), baseline, average, songs,
            new KnobAdvice(-5, 4.7), new KnobAdvice(3, -3.1), new KnobAdvice(0, 0.3), new KnobAdvice(-2, 2.0));

    [Fact]
    public void Knobs_AreGainLowMidHigh_WithTheirTurnAndWhy()
    {
        var knobs = MixerHelpView.Knobs(Advice());

        Assert.Equal(["Gain", "Low", "Mid", "High"], knobs.Select(k => k.Name));
        Assert.Equal(["trim", "under 250 Hz", "250 Hz–4 kHz", "over 4 kHz"], knobs.Select(k => k.Range));
        Assert.Equal(["−5", "+3", "0", "−2"], knobs.Select(k => k.Value));
        Assert.Equal(["Down 5", "Up 3", "Leave", "Down 2"], knobs.Select(k => k.Say));
        Assert.Equal(
            ["4.7 dB louder than tonight", "3.1 dB less than typical", "about typical", "2.0 dB more than typical"],
            knobs.Select(k => k.Why));
    }

    [Fact]
    public void Knob_PointerTurnsWithTheMove_UpTo6Decibels()
    {
        Assert.Equal(-112.5, MixerHelpView.Knobs(Advice())[0].Angle);
        Assert.Equal(0, MixerHelpView.Knobs(Advice())[2].Angle);
        Assert.Equal(135, new MixerKnob("Gain", "trim", "+9", "Up 9", "", 9).Angle);
    }

    [Fact]
    public void Footer_Tonight()
        => Assert.Equal("Music track −8.5 LUFS · tonight −13.2 LUFS over 6 songs", MixerHelpView.Footer(Advice()));

    [Fact]
    public void Footer_BeforeTonightsFirstSong_NamesYourSongs()
    {
        Assert.Equal("Music track −8.5 LUFS · your songs −13.2 LUFS over 1 song",
            MixerHelpView.Footer(Advice(MixerBaseline.Library, songs: 1)));
        Assert.Equal("your songs", MixerHelpView.Knobs(Advice(MixerBaseline.Library))[0].Why[^10..]);
    }

    [Fact]
    public void NothingToCompareWith_SaysSo()
    {
        var advice = Advice(MixerBaseline.None, null, 0) with { Gain = new KnobAdvice(0, 0) };

        Assert.Equal("Music track −8.5 LUFS · no other song measured yet", MixerHelpView.Footer(advice));
        Assert.Equal("nothing to compare with yet", MixerHelpView.Knobs(advice)[0].Why);
    }

    [Fact]
    public void ButtonTitle_SaysWhenTheSongNeedsAMove()
    {
        Assert.Equal("Mixer help for the music channel: this song needs a move", MixerHelpView.ButtonTitle(Advice()));
        Assert.Equal("Mixer help for the music channel", MixerHelpView.ButtonTitle(null));
    }
}
