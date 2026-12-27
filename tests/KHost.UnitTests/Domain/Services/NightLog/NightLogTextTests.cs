using KHost.Abstractions.Models;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;

namespace KHost.UnitTests.Domain.Services.NightLog;

/// <summary>The words, figures and file the night log makes of its events.</summary>
public class NightLogTextTests
{
    private static readonly DateTime Eight = new(2026, 12, 24, 2, 0, 0, DateTimeKind.Utc);

    private static NightEvent Sung(int minute, int played, int? wait = null, Guid? singer = null) => new()
    {
        Kind = NightEventKind.SongSung, OccurredAt = Eight.AddMinutes(minute), SingerId = singer ?? Guid.NewGuid(),
        PlayedSeconds = played, WaitSeconds = wait, SongTitle = "Song",
    };

    [Fact]
    public void ASongSung_ReadsWithItsLengthWaitAndNote()
    {
        var line = NightLogText.Describe(new NightEvent
        {
            Kind = NightEventKind.SongSung, SongTitle = "Golden Static", SongArtist = "Neon Harbor",
            PlayedSeconds = 232, WaitSeconds = 480, Note = "key −1",
        });

        Assert.Equal("Sang “Golden Static” – Neon Harbor", line.Text);
        Assert.Equal("3:52 · waited 8 min · key −1", line.Detail);
    }

    [Fact]
    public void ASongStoppedEarly_SaysHowFarItGot()
    {
        var line = NightLogText.Describe(new NightEvent
        {
            Kind = NightEventKind.SongStopped, SongTitle = "Endless Encore", PlayedSeconds = 100, SongSeconds = 372,
        });

        Assert.Equal("Stopped “Endless Encore” early", line.Text);
        Assert.Equal("1:40 of 6:12", line.Detail);
    }

    [Fact]
    public void ASongStoppedBeforeItPlayed_SaysSo()
        => Assert.Equal("Stopped “X” before it started",
            NightLogText.Describe(new NightEvent { Kind = NightEventKind.SongStopped, SongTitle = "X", PlayedSeconds = 0 }).Text);

    [Fact]
    public void AnUnknownSong_ReadsAsASong()
        => Assert.Equal("Added a song", NightLogText.Describe(new NightEvent { Kind = NightEventKind.SongQueued }).Text);

    [Fact]
    public void EveryKind_HasWordsAndACategory()
    {
        foreach (var kind in Enum.GetValues<NightEventKind>())
        {
            var line = NightLogText.Describe(new NightEvent { Kind = kind, SongTitle = "T", AmountInCents = 500, Places = 2 });

            Assert.False(string.IsNullOrWhiteSpace(line.Text));
            Assert.NotEqual(kind.ToString(), line.Text);
            Assert.False(string.IsNullOrWhiteSpace(NightLogText.LabelOf(NightLogText.CategoryOf(kind))));
        }
    }

    [Theory]
    [InlineData(NightEventKind.SongSung, NightLogCategory.Songs)]
    [InlineData(NightEventKind.SongQueued, NightLogCategory.Queue)]
    [InlineData(NightEventKind.SingerRemovedIdle, NightLogCategory.Singers)]
    [InlineData(NightEventKind.MovedUpForTip, NightLogCategory.Tips)]
    [InlineData(NightEventKind.AdPlayed, NightLogCategory.BreakMusicAndAds)]
    [InlineData(NightEventKind.SignupsLocked, NightLogCategory.Show)]
    [InlineData(NightEventKind.DownloadFailed, NightLogCategory.Problems)]
    public void Categories(NightEventKind kind, NightLogCategory category)
        => Assert.Equal(category, NightLogText.CategoryOf(kind));

    [Theory]
    [InlineData(20, "under a minute")]
    [InlineData(60, "1 min")]
    [InlineData(869, "14 min")]
    public void Minutes(int seconds, string expected) => Assert.Equal(expected, NightLogText.Minutes(seconds));

    [Theory]
    [InlineData(49, "49 min")]
    [InlineData(226, "3 h 46 min")]
    public void HoursAndMinutes(int minutes, string expected)
        => Assert.Equal(expected, NightLogText.HoursAndMinutes(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Totals_CountTheNight()
    {
        var ann = Guid.NewGuid();
        var luis = Guid.NewGuid();
        NightEvent[] night =
        [
            new() { Kind = NightEventKind.AppStarted, OccurredAt = Eight },
            new() { Kind = NightEventKind.SingerJoined, OccurredAt = Eight.AddMinutes(1), SingerId = ann, FirstTime = true },
            new() { Kind = NightEventKind.SingerJoined, OccurredAt = Eight.AddMinutes(2), SingerId = luis },
            Sung(10, 228, wait: 600, singer: ann),
            Sung(20, 200, wait: 300, singer: luis),
            new() { Kind = NightEventKind.SongStopped, OccurredAt = Eight.AddMinutes(30), SingerId = ann, PlayedSeconds = 100 },
            new() { Kind = NightEventKind.SongStopped, OccurredAt = Eight.AddMinutes(35), SingerId = luis, PlayedSeconds = 0 },
            new() { Kind = NightEventKind.Tip, OccurredAt = Eight.AddMinutes(40), SingerId = ann, AmountInCents = 500 },
            new() { Kind = NightEventKind.Tip, OccurredAt = Eight.AddMinutes(41), SingerId = ann, AmountInCents = 1000 },
        ];

        var totals = NightLogTotals.From(night);

        Assert.Equal(Eight, totals.StartedAt);
        Assert.Equal(4, totals.SongsSung);
        Assert.Equal(2, totals.Singers);
        Assert.Equal(1, totals.FirstTimers);
        Assert.Equal(TimeSpan.FromSeconds(528), totals.Singing);
        Assert.Equal(TimeSpan.FromSeconds(450), totals.AverageWait);
        Assert.Equal(1, totals.Stopped);
        Assert.Equal(1500, totals.TipsInCents);
    }

    /// <summary>Each singer's row counts every turn taken off the queue; the strip under it must add up the same.</summary>
    [Fact]
    public void SongsSung_CountsStoppedTurnsLikeEachSingersRow()
    {
        // Given one song sung through, one stopped part way and one stopped before it started
        NightEvent[] night =
        [
            Sung(10, 228),
            new() { Kind = NightEventKind.SongStopped, OccurredAt = Eight.AddMinutes(20), SingerId = Guid.NewGuid(), PlayedSeconds = 90 },
            new() { Kind = NightEventKind.SongStopped, OccurredAt = Eight.AddMinutes(30), SingerId = Guid.NewGuid(), PlayedSeconds = 0 },
        ];

        // When the night is totalled
        var totals = NightLogTotals.From(night);

        // Then all three count as sung, and the one that played part way also counts as stopped early
        Assert.Equal(3, totals.SongsSung);
        Assert.Equal(1, totals.Stopped);
    }

    [Fact]
    public void Totals_OfAnEmptyNight_AreZero()
    {
        var totals = NightLogTotals.From([]);

        Assert.Null(totals.StartedAt);
        Assert.Null(totals.AverageWait);
        Assert.Equal(0, totals.SongsSung);
    }

    [Fact]
    public void SongsPerSlot_CountsSongsSungInEachQuarterHour()
    {
        NightEvent[] night = [Sung(1, 200), Sung(14, 200), Sung(16, 200), Sung(50, 200),
            new() { Kind = NightEventKind.SongStopped, OccurredAt = Eight.AddMinutes(5) }];

        Assert.Equal([2, 1, 0, 1], NightLogTotals.SongsPerSlot(night, Eight, Eight.AddMinutes(52)));
        Assert.Empty(NightLogTotals.SongsPerSlot(night, Eight, Eight));
    }

    [Theory]
    [InlineData(true, false, 10, null, 200, true)]   // ran out by itself
    [InlineData(false, true, 10, null, 200, true)]   // the venue's outro stop
    [InlineData(false, false, 181, 180, 200, true)]  // stopped after the last word
    [InlineData(false, false, 179, 180, 300, false)] // stopped before it
    [InlineData(false, false, 180, null, 200, true)] // 90% through, no words known
    [InlineData(false, false, 100, null, 200, false)]
    [InlineData(false, false, 100, null, null, false)]
    public void WasSung(bool ranOut, bool outroStop, int reached, int? lastWord, int? length, bool expected)
        => Assert.Equal(expected, NightLogRules.WasSung(ranOut, outroStop, TimeSpan.FromSeconds(reached),
            lastWord is { } w ? TimeSpan.FromSeconds(w) : null, length is { } l ? TimeSpan.FromSeconds(l) : null));

    [Fact]
    public void Notes_ForAQueuedSong_SayWhoAskedTheNameKeySpeedAndDedication()
    {
        var performance = new Performance { Pitch = -2, Tempo = 5, SingerNotes = "For Sam" };

        Assert.Equal("remote sign-up · as “DJ P” · key −2 · speed +5% · “For Sam”",
            NightLogNotes.ForQueued(performance, "DJ P", EnqueueOrigin.Remote));
        Assert.Null(NightLogNotes.ForQueued(new Performance(), null, EnqueueOrigin.Host));
    }

    [Fact]
    public void Notes_ForASongSung_NameTheAliasOnlyWhenItDiffers()
    {
        Assert.Null(NightLogNotes.ForSung(new Performance { SungAs = "Priya" }, "Priya"));
        Assert.Equal("sung as “Ann & Sam”", NightLogNotes.ForSung(new Performance { SungAs = "Ann & Sam" }, "Ann"));
    }

    [Fact]
    public void Csv_HasAHeaderAndARowPerEvent_InLocalTime()
    {
        var csv = NightLogCsv.Build(
        [
            new NightEvent { Kind = NightEventKind.SongSung, OccurredAt = Eight, SingerName = "Priya", SongTitle = "Golden Static",
                SongArtist = "Neon Harbor", PlayedSeconds = 232, SongSeconds = 240, WaitSeconds = 480 },
            new NightEvent { Kind = NightEventKind.Tip, OccurredAt = Eight.AddMinutes(5), SingerName = "Kev", AmountInCents = 550 },
        ], TimeZoneInfo.Utc);

        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal(string.Join(',', NightLogCsv.Header), lines[0]);
        Assert.StartsWith("2026-12-24 02:00:00,Songs,Sang “Golden Static” – Neon Harbor,Priya,Golden Static,Neon Harbor,232,240,480,,", lines[1]);
        Assert.Contains(",5.50,", lines[2]);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a, b", "\"a, b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("-5", "'-5")]
    [InlineData(null, "")]
    public void Csv_Cells_AreQuotedAndNeverRunAsFormulas(string? value, string expected)
        => Assert.Equal(expected, NightLogCsv.Cell(value));

    [Fact]
    public void Csv_FileName_IsTheNightsDate()
        => Assert.Equal("night-log-2026-12-23.csv", NightLogCsv.FileName(new DateTime(2026, 12, 23, 20, 2, 0)));

    [Fact]
    public void ASkip_SaysWhichSkipAndWhatItDid()
    {
        var line = NightLogText.Describe(new NightEvent { Kind = NightEventKind.SingerSkipped, Places = 2, Note = "moved behind Cy" });

        Assert.Equal("Skipped (2nd skip)", line.Text);
        Assert.Equal("moved behind Cy", line.Detail);
        Assert.Equal(NightLogCategory.Queue, NightLogText.CategoryOf(NightEventKind.SingerSkipped));
    }

    [Theory]
    [InlineData(1, "1st")]
    [InlineData(2, "2nd")]
    [InlineData(3, "3rd")]
    [InlineData(4, "4th")]
    [InlineData(11, "11th")]
    [InlineData(12, "12th")]
    [InlineData(13, "13th")]
    [InlineData(21, "21st")]
    [InlineData(22, "22nd")]
    public void Ordinal_Reads(int n, string expected) => Assert.Equal(expected, NightLogText.Ordinal(n));
}
