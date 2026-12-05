using KHost.Domain.Services.ShortMode;

namespace KHost.UnitTests.Domain.Services.ShortMode;

/// <summary>Bars described from made-up audio: tones, silence and clicks at 22050 Hz.</summary>
public class BarAnalysisTests
{
    private const int Rate = BarAnalysis.SampleRate;

    private static float[] Tone(double hertz, double seconds, double amplitude = 0.5)
        => [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(n => (float)(amplitude * Math.Sin(2 * Math.PI * hertz * n / Rate)))];

    [Fact]
    public void Of_OneEntryPerBar()
        => Assert.Equal(3, BarAnalysis.Of(Tone(440, 8), [0, 2, 4, 6]).Count);

    [Fact]
    public void Of_AnA_PutsItsEnergyOnA()
    {
        var chroma = BarAnalysis.Of(Tone(440, 6), [1, 3])[0].Chroma;

        Assert.Equal(9, Array.IndexOf(chroma, chroma.Max()));   // C=0 … A=9
        Assert.Equal(1, Math.Sqrt(chroma.Sum(c => c * c)), 6);
    }

    [Fact]
    public void Of_AC_PutsItsEnergyOnC()
    {
        var chroma = BarAnalysis.Of(Tone(261.63, 6), [1, 3])[0].Chroma;

        Assert.Equal(0, Array.IndexOf(chroma, chroma.Max()));
    }

    [Fact]
    public void Of_Rms_IsTheBarsLevel()
        => Assert.Equal(0.5 / Math.Sqrt(2), BarAnalysis.Of(Tone(440, 6), [1, 3])[0].Rms, 3);

    [Fact]
    public void Of_Silence_IsAZeroLevelAndNoRhythm()
    {
        var bar = BarAnalysis.Of(new float[Rate * 6], [1, 3])[0];

        Assert.Equal(0, bar.Rms);
        Assert.All(bar.Rhythm, step => Assert.Equal(0, step));
    }

    /// <summary>A click at the start of each half of the bar: the rhythm peaks near steps 0 and 8.</summary>
    [Fact]
    public void Of_Clicks_ShowWhereTheHitsLand()
    {
        var samples = new float[Rate * 6];
        foreach (var at in new[] { 2.0, 3.0 })
            for (var n = 0; n < 200; n++) samples[(int)(at * Rate) + n] = n % 2 == 0 ? 0.9f : -0.9f;

        var rhythm = BarAnalysis.Of(samples, [2, 4])[0].Rhythm;

        var loudest = rhythm.Select((v, i) => (v, i)).OrderByDescending(x => x.v).Take(2).Select(x => x.i).Order().ToArray();
        Assert.InRange(loudest[0], 0, 1);
        Assert.InRange(loudest[1], 7, 9);
    }

    [Fact]
    public void Of_ABarPastTheEndOfTheAudio_IsSilentNotAFailure()
        => Assert.Equal(0, BarAnalysis.Of(Tone(440, 2), [0, 1, 4, 6])[2].Rms);
}
