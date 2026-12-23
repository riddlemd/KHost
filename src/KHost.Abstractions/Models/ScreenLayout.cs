namespace KHost.Abstractions.Models;

/// <summary>Where a venue puts each component the screen can show, how big, and at which moments of
/// the night: a top row and a bottom row, each ordered left to right, with the words between them.
/// One entry per <see cref="ScreenItem"/>; a component with no entry is not shown.</summary>
/// <remarks>Nothing stacks within a row except the full-width components (marquee, lyric bar), which
/// share one stretching column in list order. A row with none of those has a gap that takes the
/// spare width: components before it sit left, after it right. The words take the full width
/// between the rows. Saved whole with the venue; a venue that has never saved one reads its older
/// placement settings instead (see <c>ScreenLayouts.Resolve</c> in KHost.Common).</remarks>
public sealed class ScreenLayout
{
    /// <summary>The placed components, at most one per <see cref="ScreenItem"/>.</summary>
    public List<ScreenLayoutItem> Items { get; set; } = [];

    /// <summary>How many of the top row's components sit before its gap (at the left).</summary>
    public int TopGap { get; set; }

    /// <summary>How many of the bottom row's components sit before its gap (at the left).</summary>
    public int BottomGap { get; set; }

    /// <summary>How far the top row sits in from the screen's top edge, as a percent of its shorter
    /// side. Each edge has its own because a TV crops its edges by different amounts. Null in a layout
    /// saved before then: it takes the venue's single edge margin (see <c>ScreenLayouts.Resolve</c>).
    /// Zero takes the screen's own.</summary>
    public double? MarginTop { get; set; }

    /// <summary>How far the bottom row sits in from the screen's bottom edge; as <see cref="MarginTop"/>.</summary>
    public double? MarginBottom { get; set; }

    /// <summary>How far both rows sit in from the screen's left edge; as <see cref="MarginTop"/>.</summary>
    public double? MarginLeft { get; set; }

    /// <summary>How far both rows sit in from the screen's right edge; as <see cref="MarginTop"/>.</summary>
    public double? MarginRight { get; set; }

    /// <summary>An independent copy, items included; changing one never affects the other.</summary>
    public ScreenLayout Clone() => new()
    {
        Items = [.. Items.Select(e => new ScreenLayoutItem { Item = e.Item, Slot = e.Slot, Order = e.Order, Size = e.Size, Moments = e.Moments })],
        TopGap = TopGap,
        BottomGap = BottomGap,
        MarginTop = MarginTop,
        MarginBottom = MarginBottom,
        MarginLeft = MarginLeft,
        MarginRight = MarginRight,
    };
}

/// <summary>One component's place on the screen.</summary>
public sealed class ScreenLayoutItem
{
    /// <summary>What is placed.</summary>
    public ScreenItem Item { get; set; }

    /// <summary>Which row; <see cref="ScreenSlot.Off"/> is not shown.</summary>
    public ScreenSlot Slot { get; set; }

    /// <summary>Its place in its row, left to right, from 0.</summary>
    public int Order { get; set; }

    /// <summary>How big it is drawn. Medium when unset.</summary>
    public ScreenItemSize Size { get; set; }

    /// <summary>The moments of the night it is on screen.</summary>
    public ScreenMoments Moments { get; set; }
}

/// <summary>Everything the screen can place.</summary>
/// <remarks>A venue's saved layout holds these by number, so values are appended, never reordered.</remarks>
public enum ScreenItem
{
    /// <summary>The scrolling band naming who is up next.</summary>
    Marquee = 0,

    /// <summary>The lyric progress (bars or the outro box), as the venue's Lyric progress setting draws it.</summary>
    LyricProgress = 1,

    /// <summary>The venue's chosen QR code for guests.</summary>
    GuestQrCode = 2,

    /// <summary>The song being sung and its artist.</summary>
    SongTitle = 3,

    /// <summary>Who is on the mic.</summary>
    SingerName = 4,

    /// <summary>The next singer and their song.</summary>
    UpNext = 5,

    /// <summary>The card naming the break music while it plays.</summary>
    BreakMusicCard = 6,

    /// <summary>The venue's logo, small.</summary>
    VenueLogo = 7,

    /// <summary>The host's (the KJ company's) logo, small.</summary>
    HostLogo = 8,
}

/// <summary>Which row a component is in.</summary>
public enum ScreenSlot
{
    /// <summary>Not shown.</summary>
    Off = 0,

    /// <summary>The row along the top edge.</summary>
    Top = 1,

    /// <summary>The row along the bottom edge.</summary>
    Bottom = 2,
}

/// <summary>An item's size in steps, not pixels, since only the display knows its own resolution.</summary>
/// <remarks>Medium is the zero value, so an unset size reads as medium. Appended, never reordered.</remarks>
public enum ScreenItemSize
{
    /// <summary>The default.</summary>
    Medium = 0,

    /// <summary>Smaller than medium.</summary>
    Small = 1,

    /// <summary>Larger than medium.</summary>
    Large = 2,

    /// <summary>The largest step, for a room that reads it from across the floor.</summary>
    ExtraLarge = 3,
}

/// <summary>The moments of the night, as flags: an item is on screen at every moment it names.</summary>
[Flags]
public enum ScreenMoments
{
    /// <summary>Never shown.</summary>
    None = 0,

    /// <summary>Whenever no song plays: the next-singer card, break music, an ad, the idle picture.</summary>
    BetweenSingers = 1,

    // 2 and 8 were a song's intro and outro, now part of Singing, and 16 was break music, now part of
    // BetweenSingers; a layout saved with them reads them so (ScreenLayouts.Normalise). Never reuse them.

    /// <summary>While a song plays, from its start to its end.</summary>
    Singing = 4,

    /// <summary>Every moment.</summary>
    All = BetweenSingers | Singing,
}
