using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.SilentIntros;

namespace KHost.UnitTests.Domain.Services.SilentIntros;

/// <summary>Where a song with a silent start begins: where its sound does, never cutting into the
/// run-up the host keeps before the first words.</summary>
public class SilentIntroRulesTests
{
    [Fact]
    public void SoundStartsAt_ASongThatOpensSilent_IsWhereTheSilenceEnds()
        => Assert.Equal(23.41, SilentIntroRules.SoundStartsAt("""
            [silencedetect @ 0x6000] silence_start: 0
            [silencedetect @ 0x6000] silence_end: 23.41 | silence_duration: 23.41
            [silencedetect @ 0x6000] silence_start: 140.2
            [silencedetect @ 0x6000] silence_end: 141.9 | silence_duration: 1.7
            """));

    /// <summary>ffmpeg can report the first silence a hair before zero.</summary>
    [Fact]
    public void SoundStartsAt_ASilenceReportedJustBeforeZero_StillCounts()
        => Assert.Equal(12.5, SilentIntroRules.SoundStartsAt("""
            [silencedetect @ 0x1] silence_start: -0.0213
            [silencedetect @ 0x1] silence_end: 12.5 | silence_duration: 12.52
            """));

    [Fact]
    public void SoundStartsAt_ASongWhoseFirstSilenceComesLater_StartsAtOnce()
        => Assert.Equal(0, SilentIntroRules.SoundStartsAt("""
            [silencedetect @ 0x1] silence_start: 61.3
            [silencedetect @ 0x1] silence_end: 64 | silence_duration: 2.7
            """));

    [Fact]
    public void SoundStartsAt_NoSilenceAtAll_StartsAtOnce()
        => Assert.Equal(0, SilentIntroRules.SoundStartsAt("size=N/A time=00:03:00.00 bitrate=N/A"));

    /// <summary>Silent for all of what was read: nothing to trust, so nothing is cut.</summary>
    [Fact]
    public void SoundStartsAt_SilentAllTheWayThrough_IsUnknown()
        => Assert.Null(SilentIntroRules.SoundStartsAt("[silencedetect @ 0x1] silence_start: 0"));

    // sound, first words, grace → start
    [Theory]
    [InlineData(25, 40.0, 5, 25)]   // music long before the words: cut to the music
    [InlineData(25, 27.0, 5, 22)]   // words soon after the music: keep the grace before them
    [InlineData(25, 10.0, 5, 5)]    // words in the silence (spoken intro): the grace before the words
    [InlineData(25, 27.0, 0, 24)]   // no grace set: 3 s kept
    [InlineData(25, 27.0, 10, 17)]
    public void StartAt_TimedWords_CutsTheSilenceButKeepsTheRunUpBeforeTheWords(double sound, double words, int grace, double start)
        => Assert.Equal(start, SilentIntroRules.StartAt(sound, words, grace));

    /// <summary>A song whose words KHost cannot see (CD+G, video): its own title card shows during the
    /// silence, so the run-up is kept before the music instead.</summary>
    [Theory]
    [InlineData(25, 5, 20)]
    [InlineData(25, 0, 22)]
    public void StartAt_NoTimedWords_KeepsTheRunUpBeforeTheMusic(double sound, int grace, double start)
        => Assert.Equal(start, SilentIntroRules.StartAt(sound, null, grace));

    /// <summary>A cut under <see cref="SilentIntroRules.MinimumCutSeconds"/> is not worth the jump.</summary>
    [Theory]
    [InlineData(0, null, 5)]
    [InlineData(4.5, null, 3)]
    [InlineData(4.5, 40.0, 5)]
    public void StartAt_LessThanTheSmallestCut_StartsAtTheTop(double sound, double? words, int grace)
        => Assert.Equal(0, SilentIntroRules.StartAt(sound, words, grace));

    /// <summary>The grace is honoured as the screen honours it, whatever a hand-edited setting says.</summary>
    [Fact]
    public void StartAt_AGracePastTheMaximum_KeepsTheMaximum()
        => Assert.Equal(30 - LeadInGrace.MaxSeconds, SilentIntroRules.StartAt(40, 30, 99));

    [Fact]
    public void BuildArguments_ReadsTheStartOfTheRoomsMixForSilence()
    {
        var arguments = SilentIntroRules.BuildArguments([new("/music/creep.mp3")]);

        Assert.Contains("/music/creep.mp3", arguments);
        Assert.Contains(arguments, a => a.Contains("silencedetect"));
        var t = arguments.ToList().IndexOf("-t");
        Assert.Equal(SilentIntroRules.ReadSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), arguments[t + 1]);
        Assert.Equal(["-f", "null", "-"], arguments.TakeLast(3));
    }

    [Fact]
    public void BuildArguments_Stems_AreMixedAtTheirLevelsFirst()
    {
        var arguments = SilentIntroRules.BuildArguments([new("http://a/music.ogg", 100), new("http://a/backing.ogg", 60)]);

        var graph = arguments[arguments.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("amix=inputs=2", graph);
        Assert.Contains("silencedetect", graph);
    }
}
