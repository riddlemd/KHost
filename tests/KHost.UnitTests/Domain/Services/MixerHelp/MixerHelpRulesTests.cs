using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.MixerHelp;

namespace KHost.UnitTests.Domain.Services.MixerHelp;

/// <summary>What a song's measurement says to do on the music channel: the gain evens it with tonight's
/// songs, and a band moves only when it is 2 dB or more off typical.</summary>
public class MixerHelpRulesTests
{
    // Jolene (KaraFun, lead vocal off) as measured by the spike, against a library averaging -13.2 LUFS.
    private static readonly SongTone Jolene = new(-14.3, -21.280238, -20.607975, -36.905035);

    [Fact]
    public void Advise_Jolene_MatchesTheSpike()
    {
        var advice = MixerHelpRules.Advise(Jolene, MixerBaseline.Tonight, -13.2, 6);

        Assert.Equal(new KnobAdvice(1, -1.1), advice.Gain);
        Assert.Equal(new KnobAdvice(2, -2.2), advice.Low);
        Assert.Equal(new KnobAdvice(-2, 2.4), advice.Mid);
        Assert.Equal(new KnobAdvice(3, -3.0), advice.High);
        Assert.True(advice.NeedsMove);
        Assert.Equal(MixerBaseline.Tonight, advice.Baseline);
        Assert.Equal(6, advice.BaselineSongs);
    }

    [Theory]
    [InlineData(1.9, 0)]
    [InlineData(-1.9, 0)]
    [InlineData(2.0, -2)]
    [InlineData(-2.0, 2)]
    [InlineData(3.4, -3)]
    [InlineData(3.5, -4)]
    public void Knob_Band_MovesOnlyFrom2Decibels(double offset, int move)
        => Assert.Equal(move, MixerHelpRules.Knob(offset, MixerHelpRules.BandDeadband).Move);

    [Theory]
    [InlineData(0.9, 0)]
    [InlineData(1.0, -1)]
    [InlineData(-4.7, 5)]
    public void Knob_Gain_MovesFrom1Decibel(double offset, int move)
        => Assert.Equal(move, MixerHelpRules.Knob(offset, MixerHelpRules.GainDeadband).Move);

    [Fact]
    public void Advise_NothingToCompareWith_LeavesTheGain()
    {
        var loud = new SongTone(-8.5, -15.0, -17.3, -30.0);

        var advice = MixerHelpRules.Advise(loud, MixerBaseline.Tonight, null, 4);

        Assert.Equal(0, advice.Gain.Move);
        Assert.Equal(MixerBaseline.None, advice.Baseline);
        Assert.Equal(0, advice.BaselineSongs);
    }

    [Fact]
    public void Advise_TypicalTrackAtTonightsLevel_NeedsNoMove()
    {
        var typical = new SongTone(-13.2, -13.2 + MixerHelpRules.TypicalLow, -13.2 + MixerHelpRules.TypicalMid,
            -13.2 + MixerHelpRules.TypicalHigh);

        Assert.False(MixerHelpRules.Advise(typical, MixerBaseline.Tonight, -13.2, 3).NeedsMove);
    }

    [Fact]
    public void Advise_LoudTrack_TurnsTheGainDown()
    {
        var advice = MixerHelpRules.Advise(new SongTone(-8.5, -15.0, -17.3, -30.0), MixerBaseline.Library, -13.2, 32);

        Assert.Equal(-5, advice.Gain.Move);
        Assert.Equal(4.7, advice.Gain.Offset);
    }

    // ffmpeg's log from a real run over Jolene's backing stems, trimmed to what it prints at info.
    private const string Log = """
        [Parsed_astats_15 @ 0x773b02a040] Overall
        [Parsed_astats_15 @ 0x773b02a040] RMS level dB: -36.905035
        [Parsed_astats_12 @ 0x773b029e00] Overall
        [Parsed_astats_12 @ 0x773b029e00] RMS level dB: -20.607975
        [Parsed_astats_7 @ 0x773b029a40] Overall
        [Parsed_astats_7 @ 0x773b029a40] RMS level dB: -21.280238
        [Parsed_ebur128_4 @ 0x773b029800] Summary:

          Integrated loudness:
            I:         -14.3 LUFS
            Threshold: -24.5 LUFS
        """;

    [Fact]
    public void Parse_RealLog_ReadsLowMidHighByFilterOrder()
        => Assert.Equal(Jolene, MixerHelpRules.Parse(Log));

    [Fact]
    public void Parse_ABandMissing_IsNull()
        => Assert.Null(MixerHelpRules.Parse(Log.Replace("[Parsed_astats_12 @ 0x773b029e00] RMS level dB: -20.607975", "")));

    [Fact]
    public void Parse_NoLoudness_IsNull()
        => Assert.Null(MixerHelpRules.Parse(Log.Replace("-14.3 LUFS", "")));

    [Fact]
    public void Parse_SilentBand_IsNull()
        => Assert.Null(MixerHelpRules.Parse(Log.Replace("-36.905035", "-inf")));

    [Fact]
    public void BuildArguments_OneFile_ReadsItAsIs()
    {
        var arguments = MixerHelpRules.BuildArguments([new SongLevelsInput("/songs/a.mp4")]);
        var graph = arguments[arguments.ToList().IndexOf("-filter_complex") + 1];

        Assert.StartsWith("[0:a:0]asplit=4", graph);
        Assert.Contains("ebur128", graph);
        Assert.Equal(3, graph.Split("astats").Length - 1);
        Assert.Contains("[b]lowpass=f=250,lowpass=f=250,astats", graph);
        Assert.Contains("[c]highpass=f=250,highpass=f=250,lowpass=f=4000,lowpass=f=4000,astats", graph);
        Assert.Contains("[d]highpass=f=4000,highpass=f=4000,astats", graph);
        Assert.Equal(["-vn", "-i", "/songs/a.mp4"], arguments.Skip(7).Take(3));
        Assert.EndsWith("null -", string.Join(' ', arguments));
    }

    [Fact]
    public void BuildArguments_Stems_MixesThemAtTheirLevels()
    {
        var arguments = MixerHelpRules.BuildArguments([new SongLevelsInput("/s/ins.ogg"), new SongLevelsInput("/s/bv.ogg", 80)]);
        var graph = arguments[arguments.ToList().IndexOf("-filter_complex") + 1];

        Assert.StartsWith("[0:a:0]volume=1.000[s0];[1:a:0]volume=0.800[s1];[s0][s1]amix=inputs=2:normalize=0,asplit=4", graph);
    }
}
