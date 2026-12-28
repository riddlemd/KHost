using System.Text.Json;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The page reads these by name, so a field dropped here is a card that silently never draws.</summary>
public class StreamMediaPlayerTimedLyricsTests
{
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];

    public StreamMediaPlayerTimedLyricsTests() => _player.SendToBrowser = _sentToPage.Add;

    [Fact]
    public void SetTimedLyrics_WithAnIntroCard_CarriesItToThePage()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
            Intro = new ScreenIntroCard { Title = "Africa", Artist = "Toto", Singer = "DJ P" },
        });

        var message = JsonDocument.Parse(_sentToPage[^1]).RootElement;
        var intro = message.GetProperty("intro");

        Assert.Equal("timed-lyrics", message.GetProperty("type").GetString());
        Assert.Equal("Africa", intro.GetProperty("title").GetString());
        Assert.Equal("Toto", intro.GetProperty("artist").GetString());
        Assert.Equal("DJ P", intro.GetProperty("singer").GetString());
    }

    [Fact]
    public void SetTimedLyrics_WithBars_CarriesThemToThePageInItsOwnWords()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
            Progress = new ScreenLyricProgress
            {
                Mode = LyricProgress.Bars,
                LastWordSeconds = 72.5,
                DurationSeconds = 90,
                Lanes = [new ScreenLyricLane("#0080ff", [new ScreenSungSpan(10, 20)]), new ScreenLyricLane(null, [])],
            },
        });

        var progress = JsonDocument.Parse(_sentToPage[^1]).RootElement.GetProperty("progress");
        var lanes = progress.GetProperty("lanes");
        var span = lanes[0].GetProperty("spans")[0];

        Assert.Equal("bars", progress.GetProperty("mode").GetString());
        // Where the bar goes and how big is the layout's (the lyric-progress component), not the words'.
        Assert.False(progress.TryGetProperty("position", out _));
        Assert.False(progress.TryGetProperty("size", out _));
        Assert.Equal((72.5, 90d), (progress.GetProperty("lastWordSeconds").GetDouble(), progress.GetProperty("durationSeconds").GetDouble()));
        Assert.Equal("#0080ff", lanes[0].GetProperty("color").GetString());
        Assert.Equal(JsonValueKind.Null, lanes[1].GetProperty("color").ValueKind);
        Assert.Equal((10d, 20d), (span.GetProperty("start").GetDouble(), span.GetProperty("end").GetDouble()));
    }

    [Fact]
    public void SetTimedLyrics_WithNoProgress_SendsNullSoThePageClearsItsOwn()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
        });

        var message = JsonDocument.Parse(_sentToPage[^1]).RootElement;

        Assert.Equal(JsonValueKind.Null, message.GetProperty("progress").ValueKind);
    }

    [Fact]
    public void SetTimedLyrics_WithALeadIn_CarriesItToThePage()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
            LeadInSeconds = 3.8,
        });

        var message = JsonDocument.Parse(_sentToPage[^1]).RootElement;

        Assert.Equal(3.8, message.GetProperty("leadInSeconds").GetDouble());
    }

    [Fact]
    public void SetTimedLyrics_AMidLineLeadIn_CarriesTheSyllableItArrivesAt()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics
            {
                DurationSeconds = 90,
                Bounds = new LyricBox(0, 0, 640, 360),
                Pages = [new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 9, Lines = [new LyricLine { LeadIn = new LyricLeadIn(2, 68) { ArriveAtSyllable = 4 } }] }],
            },
        });

        var leadIn = JsonDocument.Parse(_sentToPage[^1]).RootElement
            .GetProperty("lyrics").GetProperty("pages")[0].GetProperty("lines")[0].GetProperty("leadIn");

        Assert.Equal(4, leadIn.GetProperty("arriveAtSyllable").GetInt32());
    }

    /// <summary>As the number the page compares against (LyricAlignment's own), under the page's name.</summary>
    [Fact]
    public void SetTimedLyrics_ACenteredLine_CarriesItsAlignment()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics
            {
                DurationSeconds = 90,
                Bounds = new LyricBox(0, 0, 640, 360),
                Pages = [new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 9, Lines = [new LyricLine { Alignment = LyricAlignment.Center }] }],
            },
        });

        var line = JsonDocument.Parse(_sentToPage[^1]).RootElement
            .GetProperty("lyrics").GetProperty("pages")[0].GetProperty("lines")[0];

        Assert.Equal(1, line.GetProperty("alignment").GetInt32());
    }

    [Fact]
    public void SetTimedLyrics_WithNoIntroCard_SendsNone()
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand { Lyrics = null });

        var message = JsonDocument.Parse(_sentToPage[^1]).RootElement;

        Assert.False(message.TryGetProperty("intro", out var intro) && intro.ValueKind != JsonValueKind.Null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetTimedLyrics_SaysWhetherTheWordsReplaceTheLoadedSongs(bool replacing)
    {
        _player.SetTimedLyrics(new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
            Replacing = replacing,
        });

        // Read by the page to keep a running hold rather than start the song's lead-in over.
        Assert.Equal(replacing, JsonDocument.Parse(_sentToPage[^1]).RootElement.GetProperty("replacing").GetBoolean());
    }
}

