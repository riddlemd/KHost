using KHost.Abstractions.Models;
using KHost.Domain.Services.BurnIn;

namespace KHost.UnitTests.Domain.Services.BurnIn;

/// <summary>What the painter puts on a frame at a moment in the song, read back off the pixels it
/// painted: no ffmpeg and no process, which is the point of painting apart from encoding.</summary>
/// <remarks>The frame is the lyrics' own 640x360 space, so a timing unit is a pixel and every
/// position asserted here is the one the timing names.</remarks>
public class TimedLyricsPainterTests
{
    private const int Width = 640, Height = 360;

    private static readonly LyricColor Red = new(255, 0, 0);
    private static readonly LyricColor Green = new(0, 255, 0);
    private static readonly LyricColor Blue = new(0, 0, 255);
    private static readonly LyricColor White = new(255, 255, 255);

    [Fact]
    public void Paint_BeforeTheSyllableIsSung_PaintsItOnlyInTheInactiveColor()
    {
        var ink = Read(PaintAt(OneSyllable(), 0.75), IsRed, IsWhite);

        Assert.True(ink[1].Count > 0, "the page was not on screen ahead of its first syllable");
        Assert.Equal(0, ink[0].Count);
    }

    [Fact]
    public void Paint_OnceTheSyllableIsSung_PaintsItInTheActiveColor()
    {
        var ink = Read(PaintAt(OneSyllable(), 2.25), IsRed, IsWhite);

        Assert.True(ink[0].Count > ink[1].Count * 10, $"{ink[1].Count} white pixels against {ink[0].Count} red once sung");
    }

    /// <summary>Linear with the song: half way through, the sung color stops short of where the
    /// word ends and the waiting color carries on past it.</summary>
    [Fact]
    public void Paint_HalfWayThroughTheSyllable_WipesOnlyItsLeftPart()
    {
        var ink = Read(PaintAt(OneSyllable(), 1.5), IsRed, IsWhite);
        var (red, white) = (ink[0], ink[1]);

        Assert.True(red.Count > 0 && white.Count > 0, $"red {red.Count}, white {white.Count}: expected both half way");
        Assert.True(red.MaxX < white.MaxX, $"the sung color reached x={red.MaxX}, past the waiting color at x={white.MaxX}");

        // Half the word, give or take the letter edges: the wipe is a clip across the glyphs.
        var midpoint = (red.MinX + white.MaxX) / 2.0;
        Assert.InRange(red.MaxX, midpoint - 12, midpoint + 12);
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(3.5)]
    public void Paint_OutsideThePagesWindow_PaintsNothing(double t)
        => Assert.Equal(0, Covered(PaintAt(OneSyllable(), t)));

    /// <summary>A timing that leaves the colors to the screen gets the screen's theme.</summary>
    [Fact]
    public void Paint_APageWithNoActiveColor_WipesInTheThemeColor()
    {
        var lyrics = OneSyllable(active: null);

        var ink = Read(PaintAt(lyrics, 2.25), IsThemeActive, IsRed);

        Assert.True(ink[0].Count > 100, "a sung syllable with no color of its own was not in the theme color");
        Assert.Equal(0, ink[1].Count);
    }

    /// <summary>The bar fills across its whole window: half way through the gap, half of it.</summary>
    [Fact]
    public void Paint_ACountIn_FillsInProportionToTheGap()
    {
        var ink = Read(PaintAt(CountIn(), 2.0), IsGreen, IsBlue);

        // The bar spans x 100..500, so half full ends at 300.
        Assert.InRange(ink[0].MaxX, 297, 303);
        Assert.InRange(ink[1].MaxX, 497, 500);
    }

    [Fact]
    public void Paint_ACountInBeforeItsLastSteps_ShowsNoCountdown()
        => Assert.Equal(0, Read(PaintAt(CountIn(), 0.9), IsWhite)[0].Count);

    [Fact]
    public void Paint_ACountInInItsLastSteps_CountsDown()
        => Assert.True(Read(PaintAt(CountIn(), 2.0), IsWhite)[0].Count > 50, "no countdown digit over the bar");

    /// <summary>Gone by the time the page shows, not after: a singer pre-reads the first line as it
    /// lands, often over the bar's own spot.</summary>
    [Fact]
    public void Paint_ACountIn_IsGoneByTheTimeTheNextPageArrives()
    {
        var lyrics = CountIn(pageArrivesAt: 3.0);

        Assert.True(Read(PaintAt(lyrics, 2.4), IsGreen)[0].Count > 0, "the bar left before the handover began");
        Assert.Equal(0, Covered(PaintAt(lyrics, 3.0)));
    }

    /// <summary>A bar that ends on its page leaves with the handover alone: 0.6s out, before the
    /// handover starts, it is still at full strength, where a step-long ease had it at 60%.</summary>
    [Fact]
    public void Paint_ACountInEndingOnItsPage_HoldsFullStrengthUntilTheHandover()
    {
        var lyrics = CountIn(pageArrivesAt: 4.0);

        Assert.True(Read(PaintAt(lyrics, 3.4), IsGreen)[0].Count > 0, "the bar dimmed before its handover");
        Assert.Equal(0, Read(PaintAt(lyrics, 3.9), IsGreen)[0].Count);
    }

    /// <summary>With a page arriving inside the window the bar fills to that page, not to the first
    /// word: 2.4s into a 3s run to the page is 80% of 100..500.</summary>
    [Fact]
    public void Paint_ACountInWithAPageInside_FillsToThePage()
        => Assert.InRange(Read(PaintAt(CountIn(pageArrivesAt: 3.0), 2.4), IsGreen)[0].MaxX, 417, 423);

    /// <summary>The countdown runs to the page too, so its 1 is up for the second before the page and
    /// not cut off by the handover: at 2.2 it reads 1, where counting to the word would read 2.</summary>
    [Fact]
    public void Paint_ACountInWithAPageInside_CountsDownToThePage()
    {
        // Pinned by the cap rather than by the arithmetic under test: one step can only ever show 1,
        // and two steps a step and a half out can only show 2.
        var one = WhiteMask(PaintAt(CountIn(steps: 1), 3.5));
        var two = WhiteMask(PaintAt(CountIn(steps: 2), 2.5));
        var shown = WhiteMask(PaintAt(CountIn(pageArrivesAt: 3.0), 2.2));

        Assert.True(Differing(one, two) > 50, "the reference digits 1 and 2 are not told apart");
        Assert.True(Differing(shown, one) < Differing(shown, two), "the digit a second before the page is not 1");
    }

    /// <summary>The countdown's steps are the last ones before the page: three one-second steps before
    /// 3s start at 0s, where with no page inside they start at 1s.</summary>
    [Fact]
    public void Paint_ACountInWithAPageInside_StartsItsCountdownStepsBeforeThePage()
        => Assert.True(Read(PaintAt(CountIn(pageArrivesAt: 3.0), 0.5), IsWhite)[0].Count > 50, "no countdown digit three steps before the page");

    /// <summary>The block runs from where the lead-in sets off to the line's leading edge, arriving
    /// as the first syllable lights.</summary>
    [Theory]
    [InlineData(1.0, 40)]
    [InlineData(2.0, 120)]
    [InlineData(2.99, 199.2)]
    public void Paint_ALeadIn_TravelsToTheLinesLeadingEdge(double t, double expectedCenter)
        => Assert.InRange(Read(PaintAt(LeadIn(rightToLeft: false), t), IsGreen)[0].MeanX, expectedCenter - 2, expectedCenter + 2);

    [Fact]
    public void Paint_ALeadIn_IsGoneOnceTheLineStarts()
        => Assert.Equal(0, Read(PaintAt(LeadIn(rightToLeft: false), 3.0), IsGreen)[0].Count);

    /// <summary>Arriving, the block overlaps the first letter; the letter stays whole over it.</summary>
    [Fact]
    public void Paint_ALeadInArriving_SitsUnderTheWords()
    {
        var led = LeadIn(rightToLeft: false);
        var unled = led with { Pages = [led.Pages[0] with { Lines = [led.Pages[0].Lines[0] with { LeadIn = null }] }] };

        var withBlock = WhiteMask(PaintAt(led, 2.99));
        var without = WhiteMask(PaintAt(unled, 2.99));

        Assert.Equal(0, without.Zip(withBlock).Count(pair => pair.First && !pair.Second));
    }

    /// <summary>Right to left, the same run is made into the line's right edge from outside it.</summary>
    [Fact]
    public void Paint_ALeadInRightToLeft_TravelsInToTheRightEdge()
        => Assert.InRange(Read(PaintAt(LeadIn(rightToLeft: true), 2.0), IsGreen)[0].MeanX, 578.5, 581.5);

    /// <summary>The dots sit centered over the target syllable's own ink — read here off where that
    /// syllable's wipe sits once it is fully sung — from the lead-in's own start, not before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_AMidLineLeadIn_ShowsDotsCenteredOnItsSyllableFromTheStart(bool rightToLeft)
    {
        var lyrics = MidLineLeadIn(rightToLeft);
        var sung = Read(PaintAt(lyrics, 4.5), IsGreen)[0];

        var atStart = Read(PaintAt(lyrics, 1.0), IsGreen)[0];
        var justBefore = Read(PaintAt(lyrics, 0.99), IsGreen)[0];

        Assert.Equal(0, justBefore.Count);
        Assert.True(atStart.Count > 0, "no dots painted at the lead-in's own start");
        Assert.InRange(atStart.MeanX, sung.MeanX - 10, sung.MeanX + 10);
        // Nowhere near the line's own edges, which is where a line-start lead-in would go.
        Assert.True(rightToLeft ? sung.MeanX < 540 : sung.MeanX > 260, $"the target sits at the line's end ({sung.MeanX})");
    }

    /// <summary>A third of the way through the wait one dot has gone out — the first in reading
    /// order, so physically leftmost, mirrored to the rightmost right to left.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_AMidLineLeadIn_LosesItsFirstDotAfterOneThird(bool rightToLeft)
    {
        var lyrics = MidLineLeadIn(rightToLeft);
        var all = Read(PaintAt(lyrics, 1.0), IsGreen)[0];
        var afterFirstThird = Read(PaintAt(lyrics, 2.0), IsGreen)[0];

        Assert.True(afterFirstThird.Count > 0 && afterFirstThird.Count < all.Count,
            $"expected fewer lit dots a third into the wait: all {all.Count}, after {afterFirstThird.Count}");

        if (rightToLeft) Assert.True(afterFirstThird.MaxX < all.MaxX - 5, $"the rightmost dot did not go first: {all.MaxX} -> {afterFirstThird.MaxX}");
        else Assert.True(afterFirstThird.MinX > all.MinX + 5, $"the leftmost dot did not go first: {all.MinX} -> {afterFirstThird.MinX}");
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(3.0)]
    public void Paint_AMidLineLeadIn_OutsideItsRun_PaintsNothing(double t)
        => Assert.Equal(0, Read(PaintAt(MidLineLeadIn(rightToLeft: false), t), IsGreen)[0].Count);

    [Fact]
    public void Paint_ALeadInNamingNoSyllableOfTheLine_PaintsNothing()
        => Assert.Equal(0, Read(PaintAt(MidLineLeadIn(rightToLeft: false, arriveAt: 2), 2.0), IsGreen)[0].Count);

    /// <summary>Right to left the first syllable sits rightmost and each wipes in from its right.</summary>
    [Fact]
    public void Paint_RightToLeft_MirrorsTheOrderAndTheWipe()
    {
        var rtl = Read(PaintAt(TwoSyllables(rightToLeft: true), 2.5), IsRed, IsWhite);
        var ltr = Read(PaintAt(TwoSyllables(rightToLeft: false), 2.5), IsRed, IsWhite);

        // First syllable sung and the second half way: the only white left is at the far end.
        Assert.True(rtl[1].MinX < rtl[0].MinX && rtl[1].MaxX < rtl[0].MaxX, $"right to left: white {rtl[1].MinX}..{rtl[1].MaxX}, red {rtl[0].MinX}..{rtl[0].MaxX}");
        Assert.True(ltr[0].MinX < ltr[1].MinX && ltr[0].MaxX < ltr[1].MaxX, $"left to right: white {ltr[1].MinX}..{ltr[1].MaxX}, red {ltr[0].MinX}..{ltr[0].MaxX}");

        // Laid from the box's right edge, where the lead-in arrives.
        Assert.InRange(rtl[0].MaxX, 585, 604);
    }

    [Fact]
    public void LineBoxes_StackALineWithNoPositionUnderTheOneBefore()
    {
        var boxes = TimedLyricsPainter.LineBoxes(
        [
            new LyricLine { Position = new LyricBox(10, 50, 300, 30) },
            new LyricLine(),
            new LyricLine(),
        ]);

        Assert.Equal(80, boxes[1].Y);
        Assert.Equal(boxes[1].Y + boxes[1].Height, boxes[2].Y);
    }

    // --- where a line's words sit in its box ---

    /// <summary>Centered, the words' middle is the box's middle, whichever way the song reads.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_ACenteredLine_SitsInTheMiddleOfItsBox(bool rightToLeft)
    {
        var words = Read(PaintAt(Aligned(LyricAlignment.Center, rightToLeft), 2.0), IsWhite)[0];

        Assert.InRange((words.MinX + words.MaxX) / 2.0, 397, 403);
        Assert.True(words.MinX > 300, $"the words start at x={words.MinX}, near the box's left edge (200)");
    }

    /// <summary>End is the edge the line is read towards: the right, or the left right to left.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_AnEndAlignedLine_SitsAgainstTheEdgeItIsReadTowards(bool rightToLeft)
    {
        var words = Read(PaintAt(Aligned(LyricAlignment.End, rightToLeft), 2.0), IsWhite)[0];

        if (rightToLeft) Assert.InRange(words.MinX, 200, 208);
        else Assert.InRange(words.MaxX, 592, 600);
    }

    /// <summary>Shrunk to fit, a line fills its box and has nowhere to be placed.</summary>
    [Theory]
    [InlineData(LyricAlignment.Center)]
    [InlineData(LyricAlignment.End)]
    public void Paint_ALineTooWideForItsBox_FillsItWhateverItsAlignment(LyricAlignment alignment)
    {
        var box = new LyricBox(200, 100, 120, 60);
        var words = Read(PaintAt(Aligned(alignment, rightToLeft: false, box, "HHHHHHHHHH"), 2.0), IsWhite)[0];
        var atStart = Read(PaintAt(Aligned(LyricAlignment.Start, rightToLeft: false, box, "HHHHHHHHHH"), 2.0), IsWhite)[0];

        Assert.Equal((atStart.MinX, atStart.MaxX), (words.MinX, words.MaxX));
    }

    /// <summary>A value added after this host was built is drawn as the default.</summary>
    [Fact]
    public void Paint_AnAlignmentItDoesNotKnow_DrawsTheLineAtStart()
    {
        var unknown = Read(PaintAt(Aligned((LyricAlignment)7, rightToLeft: false), 2.0), IsWhite)[0];
        var atStart = Read(PaintAt(Aligned(LyricAlignment.Start, rightToLeft: false), 2.0), IsWhite)[0];

        Assert.Equal((atStart.MinX, atStart.MaxX), (unknown.MinX, unknown.MaxX));
    }

    /// <summary>The block makes the run the timing gave it (80 here), carried along to end where the
    /// centered words start: their left end, or their right end right to left.</summary>
    [Theory]
    [InlineData(false, 2.0)]
    [InlineData(false, 2.99)]
    [InlineData(true, 2.0)]
    [InlineData(true, 2.99)]
    public void Paint_ACenteredLinesLeadIn_RunsToTheWordsLeadingEdge(bool rightToLeft, double t)
    {
        var lyrics = Aligned(LyricAlignment.Center, rightToLeft, leadIn: new LyricLeadIn(1, 120));
        var ink = Read(PaintAt(lyrics, t), IsGreen, IsWhite);
        var (block, words) = (ink[0], ink[1]);
        var left = 80 * (1 - (t - 1) / 2);

        var expected = rightToLeft ? words.MaxX + left : words.MinX - left;
        Assert.InRange(block.MeanX, expected - 6, expected + 6);
    }

    /// <summary>Off the start, the words sit further in than the box's edge, so a run measured from
    /// them could set off outside the picture: it sets off from the frame's edge instead. A line at
    /// its start makes the run as given.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_ALeadInOffTheStart_SetsOffNoFurtherOutThanTheFrame(bool rightToLeft)
    {
        var box = rightToLeft ? new LyricBox(340, 100, 300, 60) : new LyricBox(0, 100, 300, 60);
        var leadIn = new LyricLeadIn(1, box.X - 300);

        var centered = Read(PaintAt(Aligned(LyricAlignment.Center, rightToLeft, box, leadIn: leadIn), 1.0), IsGreen)[0];
        var atStart = Read(PaintAt(Aligned(LyricAlignment.Start, rightToLeft, box, leadIn: leadIn), 1.0), IsGreen)[0];

        Assert.True(centered.Count > 0, "the block was not on the frame as it set off");
        if (rightToLeft) Assert.True(centered.MinX >= Width - 7, $"set off at x={centered.MinX}, inside the frame's right edge");
        else Assert.True(centered.MaxX <= 6, $"set off at x={centered.MaxX}, inside the frame's left edge");
        Assert.Equal(0, atStart.Count);
    }

    /// <summary>The dots sit over their syllable wherever the line sits.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_ACenteredLinesMidLineLeadIn_ShowsDotsOverItsSyllable(bool rightToLeft)
    {
        var lyrics = MidLineLeadIn(rightToLeft, alignment: LyricAlignment.Center);
        var sung = Read(PaintAt(lyrics, 4.5), IsGreen)[0];
        var dots = Read(PaintAt(lyrics, 1.0), IsGreen)[0];
        var sungAtStart = Read(PaintAt(MidLineLeadIn(rightToLeft), 4.5), IsGreen)[0];

        Assert.InRange(dots.MeanX, sung.MeanX - 10, sung.MeanX + 10);
        Assert.True(Math.Abs(sung.MeanX - sungAtStart.MeanX) > 20, $"the syllable did not move with the line ({sung.MeanX} against {sungAtStart.MeanX})");
    }

    /// <summary>One page 0..5s with a line singing <paramref name="text"/> at 3s, in <paramref name="box"/>
    /// (200..600 by default), led in when <paramref name="leadIn"/> is given.</summary>
    private static TimedLyrics Aligned(
        LyricAlignment alignment, bool rightToLeft, LyricBox? box = null, string text = "HHH", LyricLeadIn? leadIn = null) => Song(
    [
        new LyricPage
        {
            ShowFromSeconds = 0,
            ShowUntilSeconds = 5,
            Active = Green,
            Inactive = White,
            Lines =
            [
                new LyricLine
                {
                    Position = box ?? new LyricBox(200, 100, 400, 60),
                    Alignment = alignment,
                    Syllables = [new(3, 4, text)],
                    LeadIn = leadIn,
                },
            ],
        },
    ], rightToLeft);

    // --- no darkened band behind the words: the outline under them is what carries over a picture ---

    /// <summary>The area around a line, where the old band used to fall, stays exactly what the
    /// picture underneath it was — untouched, not darkened — because the painter draws nothing but
    /// the words (and their chase, count-ins and lead-ins).</summary>
    [Theory]
    [InlineData(34, 170)]   // where the band's padding used to sit, left of the box
    [InlineData(100, 135)]  // above the line
    [InlineData(100, 205)]  // below the line
    public void Paint_OverAPicture_LeavesThePictureUntouchedAwayFromTheLetters(int x, int y)
        => Assert.Equal(0, Pixel(PaintAt(Lines(new LyricBox(40, 150, 300, 40)), 1), x, y).A);

    [Fact]
    public void Paint_OverBlack_LeavesTheFrameClear()
        => Assert.Equal(0, PaintAt(OneSyllable(), 0)[((Height - 1) * Width + 4) * 4 + 3]);

    [Fact]
    public void Frames_CarryStraightAlpha_BecauseFfmpegReadsRgbaAsStraight()
        => Assert.Equal(SkiaSharp.SKAlphaType.Unpremul, TimedLyricsPainter.FrameAlphaType);

    /// <summary>One page shown 0..10s with a line in each box, its words not sung until 5s.</summary>
    private static TimedLyrics Lines(params LyricBox[] boxes)
        => Song([new LyricPage
        {
            ShowFromSeconds = 0,
            ShowUntilSeconds = 10,
            Inactive = White,
            Lines = [.. boxes.Select(box => new LyricLine { Position = box, Syllables = [new(5, 6, "Hi")] })],
        }]);

    private static (int R, int G, int B, int A) Pixel(byte[] pixels, int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    private static byte[] PaintAt(TimedLyrics lyrics, double t)
    {
        var painter = new TimedLyricsPainter(lyrics, Width, Height);
        using var worker = painter.CreateWorker();
        using var frame = painter.CreateFrame();
        worker.Paint(frame, t);
        return [.. frame.Pixels];
    }

    /// <summary>How many pixels carry anything at all.</summary>
    private static int Covered(byte[] pixels) => Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] != 0);

    private static bool[] WhiteMask(byte[] pixels)
        => [.. Enumerable.Range(0, pixels.Length / 4).Select(i => IsWhite(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]))];

    private static int Differing(bool[] a, bool[] b) => a.Zip(b).Count(pair => pair.First != pair.Second);

    private sealed record Ink(int Count, int MinX, int MaxX, double MeanX);

    private static Ink[] Read(byte[] pixels, params Func<byte, byte, byte, byte, bool>[] matches)
    {
        var counts = new int[matches.Length];
        var min = Enumerable.Repeat(int.MaxValue, matches.Length).ToArray();
        var max = Enumerable.Repeat(-1, matches.Length).ToArray();
        var sum = new double[matches.Length];

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var x = i / 4 % Width;
            for (var m = 0; m < matches.Length; m++)
            {
                if (!matches[m](pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3])) continue;
                counts[m]++;
                min[m] = Math.Min(min[m], x);
                max[m] = Math.Max(max[m], x);
                sum[m] += x;
            }
        }

        return [.. Enumerable.Range(0, matches.Length).Select(m => new Ink(counts[m], min[m], max[m], counts[m] == 0 ? -1 : sum[m] / counts[m]))];
    }

    private static bool IsRed(byte r, byte g, byte b, byte a) => a > 200 && r > 200 && g < 60 && b < 60;
    private static bool IsGreen(byte r, byte g, byte b, byte a) => a > 200 && g > 200 && r < 60 && b < 60;
    private static bool IsBlue(byte r, byte g, byte b, byte a) => a > 200 && b > 200 && r < 60 && g < 60;
    private static bool IsWhite(byte r, byte g, byte b, byte a) => a > 200 && r > 200 && g > 200 && b > 200;

    private static bool IsThemeActive(byte r, byte g, byte b, byte a)
        => a > 200 && Math.Abs(r - 0x85) < 8 && Math.Abs(g - 0x58) < 8 && Math.Abs(b - 0xFA) < 8;

    private static TimedLyrics Song(IReadOnlyList<LyricPage> pages, bool rightToLeft = false, IReadOnlyList<LyricCountIn>? countIns = null) => new()
    {
        DurationSeconds = 5,
        Bounds = new LyricBox(0, 0, Width, Height),
        IsRightToLeft = rightToLeft,
        Pages = pages,
        CountIns = countIns ?? [],
    };

    /// <summary>One page, one syllable sung from 1s to 2s. Wide glyphs so the wipe covers enough
    /// pixels to measure.</summary>
    private static TimedLyrics OneSyllable(LyricColor? active) => Song(
    [
        new LyricPage
        {
            ShowFromSeconds = 0.5,
            ShowUntilSeconds = 3,
            Active = active,
            Inactive = White,
            Lines = [new LyricLine { Position = new LyricBox(40, 120, 400, 120), Syllables = [new(1, 2, "WWWW")] }],
        },
    ]);

    private static TimedLyrics OneSyllable() => OneSyllable(Red);

    private static TimedLyrics TwoSyllables(bool rightToLeft) => Song(
    [
        new LyricPage
        {
            ShowFromSeconds = 0,
            ShowUntilSeconds = 4,
            Active = Red,
            Inactive = White,
            Lines = [new LyricLine { Position = new LyricBox(40, 120, 560, 100), Syllables = [new(1, 2, "HHH"), new(2, 3, "HHH")] }],
        },
    ], rightToLeft);

    /// <summary>A bar across 100..500 from 0s to 4s, counting down its last three one-second steps.</summary>
    private static TimedLyrics CountIn(double? pageArrivesAt = null, int steps = 3) => Song(
        pageArrivesAt is { } at ? [new LyricPage { ShowFromSeconds = at, ShowUntilSeconds = at + 5 }] : [],
        countIns:
        [
            new LyricCountIn
            {
                StartSeconds = 0,
                EndSeconds = 4,
                Position = new LyricBox(100, 200, 400, 20),
                StepSeconds = 1,
                Steps = steps,
                Active = Green,
                Inactive = Blue,
            },
        ]);

    /// <summary>A line at 200..500 whose first syllable lights at 3s, led in from x=40 from 1s.</summary>
    private static TimedLyrics LeadIn(bool rightToLeft) => Song(
    [
        new LyricPage
        {
            ShowFromSeconds = 0,
            ShowUntilSeconds = 5,
            Active = Green,
            Inactive = White,
            Lines =
            [
                new LyricLine
                {
                    Position = new LyricBox(200, 100, 300, 60),
                    Syllables = [new(3, 4, "HHH")],
                    LeadIn = new LyricLeadIn(1, 40),
                },
            ],
        },
    ], rightToLeft);

    /// <summary>A lead-in from 1s into the second syllable, lit at 3s, with a 40-unit run. The first
    /// syllable is sung last, so until then the only thing in the active color is the block.</summary>
    private static TimedLyrics MidLineLeadIn(bool rightToLeft, int arriveAt = 1, LyricAlignment alignment = LyricAlignment.Start) => Song(
    [
        new LyricPage
        {
            ShowFromSeconds = 0,
            ShowUntilSeconds = 12,
            Active = Green,
            Inactive = White,
            Lines =
            [
                new LyricLine
                {
                    Position = new LyricBox(200, 100, 400, 60),
                    Alignment = alignment,
                    Syllables = [new(9, 10, "HHH "), new(3, 4, "MMM")],
                    LeadIn = new LyricLeadIn(1, 160) { ArriveAtSyllable = arriveAt },
                },
            ],
        },
    ], rightToLeft);
}
