using KHost.Abstractions.Models;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.IPC.SignalR.Contracts;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>What the venue's Lyric progress sends beside a song's words.</summary>
public class ScreenLyricProgressBuilderTests
{
    private static readonly LyricColor Blue = new(0x00, 0x80, 0xFF);
    private static readonly LyricColor Green = new(0x11, 0xA8, 0x00);

    private static readonly Media ASong = new() { Title = "Africa", FilePath = "/africa.mp4", Duration = TimeSpan.FromSeconds(200) };

    [Fact]
    public void Build_AVenueThatNeverChose_SendsNothing()
    {
        Assert.Null(ScreenLyricProgressBuilder.Build(new Venue.VenueSettings(), Duet(), ASong));
    }

    [Fact]
    public void Build_NoVenue_SendsNothing()
    {
        Assert.Null(ScreenLyricProgressBuilder.Build(null, Duet(), ASong));
    }

    [Fact]
    public void Build_NoWords_SendsNothing()
    {
        Assert.Null(ScreenLyricProgressBuilder.Build(Settings(LyricProgress.Bars), null, ASong));
    }

    /// <summary>With nothing sung there is no last word to count the outro from.</summary>
    [Fact]
    public void Build_WordsWithNothingSung_SendsNothing()
    {
        Assert.Null(ScreenLyricProgressBuilder.Build(Settings(LyricProgress.Outro), Lyrics(), ASong));
    }

    [Fact]
    public void Build_Outro_SendsTheLastWordAndTheSongsLengthWithNoLanes()
    {
        var progress = ScreenLyricProgressBuilder.Build(Settings(LyricProgress.Outro), Duet(), ASong);

        Assert.NotNull(progress);
        Assert.Equal(LyricProgress.Outro, progress.Mode);
        Assert.Equal(150, progress.LastWordSeconds);
        Assert.Equal(200, progress.DurationSeconds);
        Assert.Empty(progress.Lanes);
    }

    [Fact]
    public void Build_Bars_SendsALanePerSingerInTheirColour()
    {
        var progress = ScreenLyricProgressBuilder.Build(Settings(LyricProgress.Bars), Duet(), ASong);

        Assert.NotNull(progress);
        Assert.Equal(LyricProgress.Bars, progress.Mode);
        Assert.Equal(["#0080ff", "#11a800"], progress.Lanes.Select(lane => lane.Color));
        Assert.Equal([new ScreenSungSpan(10, 20), new ScreenSungSpan(140, 150)], progress.Lanes[0].Spans);
        Assert.Equal([new ScreenSungSpan(60, 70)], progress.Lanes[1].Spans);
    }

    /// <summary>A singer the timing gave no colour takes the screen's own.</summary>
    [Fact]
    public void Build_Bars_ALaneWithNoColour_SendsNone()
    {
        var progress = ScreenLyricProgressBuilder.Build(
            Settings(LyricProgress.Bars), Lyrics(Page(null, null, Line(10, 20))), ASong);

        Assert.NotNull(progress);
        Assert.Null(Assert.Single(progress.Lanes).Color);
    }

    [Fact]
    public void Build_TheVenuesPlacementAndSize_RideAlong()
    {
        var settings = Settings(LyricProgress.Bars);
        settings.LyricProgressPosition = LyricProgressPosition.Top;
        settings.LyricProgressSize = LyricProgressSize.Large;

        var progress = ScreenLyricProgressBuilder.Build(settings, Duet(), ASong);

        Assert.NotNull(progress);
        Assert.Equal((LyricProgressPosition.Top, LyricProgressSize.Large), (progress.Position, progress.Size));
    }

    [Fact]
    public void Build_NoSizeChosen_DrawsMedium()
    {
        var progress = ScreenLyricProgressBuilder.Build(Settings(LyricProgress.Outro), Duet(), ASong);

        Assert.NotNull(progress);
        Assert.Equal(LyricProgressSize.Medium, progress.Size);
    }

    /// <summary>The library's length is the file's; the timing's stands in where the library has none.</summary>
    [Fact]
    public void Build_ASongWithNoLengthInTheLibrary_TakesTheTimingsLength()
    {
        var progress = ScreenLyricProgressBuilder.Build(
            Settings(LyricProgress.Bars), Duet(durationSeconds: 180), Unmeasured());

        Assert.NotNull(progress);
        Assert.Equal(180, progress.DurationSeconds);
    }

    /// <summary>A timeline needs both ends.</summary>
    [Fact]
    public void Build_Bars_WithNoLengthAnywhere_SendsNothing()
    {
        Assert.Null(ScreenLyricProgressBuilder.Build(
            Settings(LyricProgress.Bars), Duet(durationSeconds: 0), Unmeasured()));
    }

    /// <summary>The box can still say "Outro"; it only goes without its countdown.</summary>
    [Fact]
    public void Build_Outro_WithNoLengthAnywhere_StillSendsTheLastWord()
    {
        var progress = ScreenLyricProgressBuilder.Build(
            Settings(LyricProgress.Outro), Duet(durationSeconds: 0), Unmeasured());

        Assert.NotNull(progress);
        Assert.Equal(150, progress.LastWordSeconds);
        Assert.Null(progress.DurationSeconds);
    }

    private static Media Unmeasured() => new() { Title = "Africa", FilePath = "/africa.mp4" };

    private static Venue.VenueSettings Settings(LyricProgress mode) => new() { LyricProgress = mode };

    /// <summary>Two singers: blue at 10–20 and 140–150, green at 60–70.</summary>
    private static TimedLyrics Duet(double durationSeconds = 240) => Lyrics(
        durationSeconds,
        Page("a", Blue, Line(10, 20)),
        Page("b", Green, Line(60, 70)),
        Page("a", Blue, Line(140, 150)));

    private static TimedLyrics Lyrics(params LyricPage[] pages) => Lyrics(240, pages);

    private static TimedLyrics Lyrics(double durationSeconds, params LyricPage[] pages) => new()
    {
        DurationSeconds = durationSeconds,
        Bounds = new LyricBox(0, 0, 640, 360),
        Pages = pages,
    };

    private static LyricPage Page(string? voice, LyricColor? active, params LyricLine[] lines) => new()
    {
        ShowFromSeconds = 0,
        ShowUntilSeconds = 240,
        Voice = voice,
        Active = active,
        Lines = lines,
    };

    private static LyricLine Line(double start, double end)
        => new() { Syllables = [new(start, (start + end) / 2, "la"), new((start + end) / 2, end, "la")] };
}
