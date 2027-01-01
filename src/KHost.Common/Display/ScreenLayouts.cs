using KHost.Abstractions.Models;

namespace KHost.Common.Display;

/// <summary>A ready-made layout a host starts from, then tweaks: applying one copies it into the venue.</summary>
public sealed record ScreenLayoutTemplate(string Id, string Name, string Description, ScreenLayout Layout);

/// <summary>Which side of its row a component sits on: before the row's bands (or gap), or after.</summary>
public enum ScreenRowSide
{
    /// <summary>Towards the left edge.</summary>
    Left,

    /// <summary>Towards the right edge.</summary>
    Right,
}

/// <summary>The rules every screen layout follows: two rows (top and bottom) of components ordered
/// left to right, a venue's layout read whole, the older settings it stands in for, and the
/// templates. What each component is lives in <see cref="ScreenComponents"/>.</summary>
public static class ScreenLayouts
{
    /// <summary>Every placeable component, in the order a layout lists them.</summary>
    public static IReadOnlyList<ScreenItem> Items { get; } = [.. ScreenComponents.All.Select(c => c.Item)];

    /// <summary>The two rows.</summary>
    public static IReadOnlyList<ScreenSlot> Rows { get; } = [ScreenSlot.Top, ScreenSlot.Bottom];

    /// <summary>Every moment, in the order of a night.</summary>
    public static IReadOnlyList<ScreenMoments> Moments { get; } = [.. ScreenComponents.Moments.Select(m => m.Moment)];

    /// <summary>Where a component may go: either row.</summary>
    public static IReadOnlyList<ScreenSlot> AllowedSlots(ScreenItem item) => Rows;

    /// <summary>The moments a component has anything to show at.</summary>
    public static ScreenMoments ApplicableMoments(ScreenItem item) => ScreenComponents.Info(item).Moments;

    /// <summary>Whether the layout sizes the component.</summary>
    public static bool HasSize(ScreenItem item) => ScreenComponents.Info(item).HasSize;

    /// <summary>Whether the component stretches across its row and stacks with the row's other bands.</summary>
    public static bool IsBand(ScreenItem item) => ScreenComponents.Info(item).IsBand;

    /// <summary>The most an edge margin can be, in percent of the screen's shorter side.</summary>
    public const double MaxEdgeMargin = 20;

    /// <summary>The venue's layout, whole and tidy (see <see cref="Normalise"/>). A venue that never
    /// saved a layout gets the one its older settings describe; no venue places nothing. An edge with
    /// no margin of its own takes the venue's single older one, so every edge has one.</summary>
    public static ScreenLayout Resolve(Venue.VenueSettings? settings)
    {
        if (settings is null) return Normalise(new ScreenLayout());

        var layout = Normalise(settings.ScreenLayout ?? FromLegacy(settings));
        // MIGRATION: single QrCodeOffset edge margin -> per-edge layout margins; remove at contracts 2.0 with QrCodeOffset
        var single = Math.Clamp(settings.QrCodeOffset, 0, MaxEdgeMargin);
        layout.MarginTop ??= single;
        layout.MarginBottom ??= single;
        layout.MarginLeft ??= single;
        layout.MarginRight ??= single;
        return layout;
    }

    /// <summary>The margin of the corner a placed component is nearest: the larger of its row's edge
    /// and its side's edge, so a display that only knows corners clears both. Null when it is off,
    /// or the layout sets neither edge.</summary>
    public static double? CornerMargin(this ScreenLayout layout, ScreenItem item)
    {
        var (rowEdge, sideEdge) = layout.CornerOf(item) switch
        {
            OverlayCorner.TopLeft => (layout.MarginTop, layout.MarginLeft),
            OverlayCorner.TopRight => (layout.MarginTop, layout.MarginRight),
            OverlayCorner.BottomLeft => (layout.MarginBottom, layout.MarginLeft),
            OverlayCorner.BottomRight => (layout.MarginBottom, layout.MarginRight),
            _ => ((double?)null, (double?)null),
        };

        if (rowEdge is null && sideEdge is null) return null;
        return Math.Max(rowEdge ?? 0, sideEdge ?? 0);
    }

    /// <summary>The entry for one component; every component has one in a normalized layout.</summary>
    public static ScreenLayoutItem Find(this ScreenLayout layout, ScreenItem item) =>
        layout.Items.First(entry => entry.Item == item);

    /// <summary>Whether the component is placed and shows at <paramref name="moments"/> (any of them).</summary>
    public static bool ShowsAt(this ScreenLayout layout, ScreenItem item, ScreenMoments moments)
    {
        var entry = layout.Items.FirstOrDefault(e => e.Item == item);
        return entry is not null && entry.Slot != ScreenSlot.Off && (entry.Moments & moments) != 0;
    }

    /// <summary>A row's components, left to right.</summary>
    public static IReadOnlyList<ScreenLayoutItem> Row(this ScreenLayout layout, ScreenSlot row) =>
        [.. layout.Items.Where(e => e.Slot == row).OrderBy(e => e.Order)];

    /// <summary>How many of a row's components sit before its gap.</summary>
    public static int GapOf(this ScreenLayout layout, ScreenSlot row) =>
        row == ScreenSlot.Top ? layout.TopGap : layout.BottomGap;

    /// <summary>Which side of its row a placed component is on: in a row with bands, before the
    /// first band is left; otherwise before the gap is left. Null when off.</summary>
    public static ScreenRowSide? SideOf(this ScreenLayout layout, ScreenItem item)
    {
        var entry = layout.Items.FirstOrDefault(e => e.Item == item);
        if (entry is null || entry.Slot == ScreenSlot.Off) return null;

        var row = layout.Row(entry.Slot).ToList();
        var index = row.FindIndex(e => e.Item == item);
        var firstBand = row.FindIndex(e => IsBand(e.Item));
        var split = firstBand >= 0 ? firstBand : layout.GapOf(entry.Slot);
        return index < split ? ScreenRowSide.Left : ScreenRowSide.Right;
    }

    /// <summary>A row in its three groups, each left to right: the left side's badges, the bands, the
    /// right side's badges.</summary>
    public static (List<ScreenItem> Left, List<ScreenItem> Bands, List<ScreenItem> Right) Groups(ScreenLayout layout, ScreenSlot row)
    {
        var left = new List<ScreenItem>();
        var bands = new List<ScreenItem>();
        var right = new List<ScreenItem>();
        foreach (var entry in layout.Row(row))
        {
            if (IsBand(entry.Item)) bands.Add(entry.Item);
            else if (layout.SideOf(entry.Item) == ScreenRowSide.Left) left.Add(entry.Item);
            else right.Add(entry.Item);
        }
        return (left, bands, right);
    }

    /// <summary>Writes a row in its one order: left side, bands, right side, the row's split after the
    /// left side. The screen reads a side from the split in a row with no band showing and from the
    /// bands' place otherwise; in this order the two always agree.</summary>
    public static void Arrange(ScreenLayout layout, ScreenSlot row, List<ScreenItem> left, List<ScreenItem> bands, List<ScreenItem> right)
    {
        var order = 0;
        foreach (var item in left.Concat(bands).Concat(right))
            layout.Find(item).Order = order++;
        if (row == ScreenSlot.Top) layout.TopGap = left.Count;
        else layout.BottomGap = left.Count;
    }

    /// <summary>Puts every row in its one order, each component keeping its side.</summary>
    public static void Tidy(ScreenLayout layout)
    {
        foreach (var row in Rows)
        {
            var (left, bands, right) = Groups(layout, row);
            Arrange(layout, row, left, bands, right);
        }
    }

    /// <summary>The corner a placed component is nearest, for anything that only knows corners.</summary>
    public static OverlayCorner? CornerOf(this ScreenLayout layout, ScreenItem item)
    {
        var entry = layout.Items.FirstOrDefault(e => e.Item == item);
        if (entry is null || entry.Slot == ScreenSlot.Off || layout.SideOf(item) is not { } side) return null;

        return (entry.Slot, side) switch
        {
            (ScreenSlot.Top, ScreenRowSide.Left) => OverlayCorner.TopLeft,
            (ScreenSlot.Top, _) => OverlayCorner.TopRight,
            (_, ScreenRowSide.Left) => OverlayCorner.BottomLeft,
            _ => OverlayCorner.BottomRight,
        };
    }

    /// <summary>A copy, so an edit to one never reaches another (templates, the saved layout).</summary>
    public static ScreenLayout Copy(this ScreenLayout layout) => layout.Clone();

    // A song was once three moments: its intro (2), the words (4) and its outro (8); any of them now
    // reads as Singing, the whole song. Break music (16) was its own moment; it now reads as
    // BetweenSingers. A layout saved then keeps showing what it showed.
    private const ScreenMoments OldSongParts = (ScreenMoments)(2 | 8);
    private const ScreenMoments OldBreakMusic = (ScreenMoments)16;

    private static ScreenMoments FoldOldMoments(ScreenMoments moments)
    {
        if ((moments & OldSongParts) != 0) moments = (moments & ~OldSongParts) | ScreenMoments.Singing;
        if ((moments & OldBreakMusic) != 0) moments = (moments & ~OldBreakMusic) | ScreenMoments.BetweenSingers;
        return moments;
    }

    /// <summary>Whether two layouts hold every edge the same distance in. Apart from
    /// <see cref="SameAs"/>, since a template places components and leaves the margins to the venue.</summary>
    public static bool SameMarginsAs(this ScreenLayout a, ScreenLayout b)
    {
        var x = Normalise(a);
        var y = Normalise(b);
        return x.MarginTop == y.MarginTop && x.MarginBottom == y.MarginBottom
            && x.MarginLeft == y.MarginLeft && x.MarginRight == y.MarginRight;
    }

    /// <summary>Whether two layouts place everything the same (where, how big, when); the edge
    /// margins are <see cref="SameMarginsAs"/>.</summary>
    public static bool SameAs(this ScreenLayout a, ScreenLayout b)
    {
        var x = Normalise(a);
        var y = Normalise(b);
        return x.TopGap == y.TopGap && x.BottomGap == y.BottomGap && x.Items.Zip(y.Items).All(p =>
            p.First.Slot == p.Second.Slot && p.First.Order == p.Second.Order
            && p.First.Size == p.Second.Size && p.First.Moments == p.Second.Moments);
    }

    /// <summary>One entry per component in <see cref="Items"/> order: a missing component or an
    /// unknown row is off, a size it does not take is medium, moments it has nothing for are
    /// dropped, a later duplicate is ignored. Each row's order is renumbered from 0 (saved order
    /// first, then list order), and each gap is held within its row.</summary>
    public static ScreenLayout Normalise(ScreenLayout layout)
    {
        var items = new List<ScreenLayoutItem>();
        foreach (var item in Items)
        {
            var saved = layout.Items.FirstOrDefault(e => e.Item == item);
            items.Add(new ScreenLayoutItem
            {
                Item = item,
                Slot = saved is not null && Rows.Contains(saved.Slot) ? saved.Slot : ScreenSlot.Off,
                Order = saved?.Order ?? 0,
                Size = saved is not null && HasSize(item) ? saved.Size : ScreenItemSize.Medium,
                // A component never placed shows whenever it has anything to, so placing it later does
                // what a host expects without a second click.
                Moments = (saved is null ? ApplicableMoments(item) : FoldOldMoments(saved.Moments)) & ApplicableMoments(item),
            });
        }

        var listOrder = Items.ToList();
        foreach (var row in Rows)
        {
            var index = 0;
            foreach (var entry in items.Where(e => e.Slot == row).OrderBy(e => e.Order).ThenBy(e => listOrder.IndexOf(e.Item)).ToList())
                entry.Order = index++;
        }
        foreach (var entry in items.Where(e => e.Slot == ScreenSlot.Off)) entry.Order = 0;

        int Count(ScreenSlot row) => items.Count(e => e.Slot == row);
        var normal = new ScreenLayout
        {
            Items = items,
            TopGap = Math.Clamp(layout.TopGap, 0, Count(ScreenSlot.Top)),
            BottomGap = Math.Clamp(layout.BottomGap, 0, Count(ScreenSlot.Bottom)),
            MarginTop = Margin(layout.MarginTop),
            MarginBottom = Margin(layout.MarginBottom),
            MarginLeft = Margin(layout.MarginLeft),
            MarginRight = Margin(layout.MarginRight),
        };

        // In its one order (left side, bands, right side), so two layouts that place everything on
        // the same sides read the same, whatever order or split they were saved with.
        Tidy(normal);
        return normal;
    }

    // Unset stays unset (the venue's single margin answers it); a set one is held within range.
    private static double? Margin(double? value) =>
        value is { } set && double.IsFinite(set) ? Math.Clamp(set, 0, MaxEdgeMargin) : null;

    // MIGRATION: venue placement settings (marquee, QR code, break music card, lyric progress position and size, hide-during-song)
    //   -> ScreenLayout; remove when every venue has a saved layout (a startup step could write one) and at contracts 2.0 with those settings
    /// <summary>The layout a venue's older placement settings describe, so it looks as it did: a
    /// component in a left corner sits before its row's bands (or gap), a right one after; in each
    /// row the marquee sits on the screen's edge, the lyric bar inside it.</summary>
    public static ScreenLayout FromLegacy(Venue.VenueSettings settings)
    {
        static ScreenMoments AllBut(bool hideDuringSong) =>
            hideDuringSong ? ScreenMoments.All & ~ScreenMoments.Singing : ScreenMoments.All;
        static ScreenSlot RowOf(OverlayCorner corner) =>
            corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? ScreenSlot.Top : ScreenSlot.Bottom;
        static ScreenRowSide SideOfCorner(OverlayCorner corner) =>
            corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? ScreenRowSide.Left : ScreenRowSide.Right;

        var qrCorner = settings.QrCodeCorner ?? OverlayCorner.BottomRight;
        var cardCorner = settings.BreakMusicCardCorner ?? OverlayCorner.BottomLeft;

        // Rank orders two components on one side: 0 sits nearer the screen's edge.
        var placed = new List<(ScreenLayoutItem Entry, ScreenRowSide? Side, int Rank)>
        {
            (new()
            {
                Item = ScreenItem.Marquee,
                Slot = !settings.MarqueeEnabled ? ScreenSlot.Off
                    : settings.MarqueePosition == MarqueePosition.Top ? ScreenSlot.Top : ScreenSlot.Bottom,
                Moments = AllBut(settings.MarqueeHideDuringSong),
            }, null, 0),
            (new()
            {
                // Placed whatever the mode: the Lyric progress setting decides whether it draws.
                Item = ScreenItem.LyricProgress,
                Slot = settings.LyricProgressPosition == LyricProgressPosition.Top ? ScreenSlot.Top : ScreenSlot.Bottom,
                Size = settings.LyricProgressSize switch
                {
                    LyricProgressSize.Small => ScreenItemSize.Small,
                    LyricProgressSize.Large => ScreenItemSize.Large,
                    _ => ScreenItemSize.Medium,
                },
                Moments = ScreenMoments.Singing,
            }, null, 0),
            (new()
            {
                // Placed whatever the source: no source chosen means no code to draw.
                Item = ScreenItem.GuestQrCode,
                Slot = RowOf(qrCorner),
                Size = settings.QrCodeSize switch
                {
                    QrCodeSize.Small => ScreenItemSize.Small,
                    QrCodeSize.Large => ScreenItemSize.Large,
                    QrCodeSize.ExtraLarge => ScreenItemSize.ExtraLarge,
                    _ => ScreenItemSize.Medium,
                },
                Moments = AllBut(settings.QrCodeHideDuringSong),
            }, SideOfCorner(qrCorner), 0),
            (new()
            {
                Item = ScreenItem.BreakMusicCard,
                Slot = settings.BreakMusicCardEnabled ? RowOf(cardCorner) : ScreenSlot.Off,
                Moments = ScreenMoments.BetweenSingers,
            }, SideOfCorner(cardCorner), 1),
        };

        var layout = new ScreenLayout();
        foreach (var row in Rows)
        {
            var inRow = placed.Where(p => p.Entry.Slot == row).ToList();
            // The marquee rides the very edge: first in the top row's stack, last in the bottom row's.
            var bands = inRow.Where(p => IsBand(p.Entry.Item))
                .OrderBy(p => (p.Entry.Item == ScreenItem.Marquee) == (row == ScreenSlot.Bottom) ? 1 : 0).ToList();
            var left = inRow.Where(p => p.Side == ScreenRowSide.Left).OrderBy(p => p.Rank).ToList();
            var right = inRow.Where(p => p.Side == ScreenRowSide.Right).OrderByDescending(p => p.Rank).ToList();

            var order = 0;
            foreach (var p in left.Concat(bands).Concat(right)) p.Entry.Order = order++;
            if (row == ScreenSlot.Top) layout.TopGap = left.Count; else layout.BottomGap = left.Count;
        }

        layout.Items = [.. placed.Select(p => p.Entry)];
        return Normalise(layout);
    }

    // MIGRATION: ScreenLayout -> mirrored into the old placement settings for plugin displays and the guest QR offer;
    //   remove at contracts 2.0, when those settings go
    /// <summary>Writes the older placement settings from a layout, so anything still reading them (a
    /// plugin display, the guest QR offer) agrees with the screen. The layout itself is saved too.</summary>
    public static void WriteLegacy(Venue.VenueSettings settings, ScreenLayout layout)
    {
        var resolved = Normalise(layout);

        var marquee = resolved.Find(ScreenItem.Marquee);
        settings.MarqueeEnabled = marquee.Slot != ScreenSlot.Off;
        settings.MarqueePosition = marquee.Slot == ScreenSlot.Top ? MarqueePosition.Top : MarqueePosition.Bottom;
        settings.MarqueeHideDuringSong = (marquee.Moments & ScreenMoments.Singing) == 0;

        var progress = resolved.Find(ScreenItem.LyricProgress);
        settings.LyricProgressPosition = progress.Slot == ScreenSlot.Top ? LyricProgressPosition.Top : LyricProgressPosition.Bottom;
        settings.LyricProgressSize = progress.Size switch
        {
            ScreenItemSize.Small => LyricProgressSize.Small,
            ScreenItemSize.Large or ScreenItemSize.ExtraLarge => LyricProgressSize.Large,
            _ => LyricProgressSize.Medium,
        };

        var qr = resolved.Find(ScreenItem.GuestQrCode);
        if (resolved.CornerOf(ScreenItem.GuestQrCode) is { } qrCorner) settings.QrCodeCorner = qrCorner;
        settings.QrCodeSize = qr.Size switch
        {
            ScreenItemSize.Small => QrCodeSize.Small,
            ScreenItemSize.Large => QrCodeSize.Large,
            ScreenItemSize.ExtraLarge => QrCodeSize.ExtraLarge,
            _ => QrCodeSize.Medium,
        };
        settings.QrCodeHideDuringSong = (qr.Moments & ScreenMoments.Singing) == 0;
        if (resolved.CornerMargin(ScreenItem.GuestQrCode) is { } qrMargin) settings.QrCodeOffset = qrMargin;

        var card = resolved.Find(ScreenItem.BreakMusicCard);
        settings.BreakMusicCardEnabled = card.Slot != ScreenSlot.Off && (card.Moments & ScreenMoments.BetweenSingers) != 0;
        if (resolved.CornerOf(ScreenItem.BreakMusicCard) is { } cardCorner) settings.BreakMusicCardCorner = cardCorner;
    }

    // ── Templates ────────────────────────────────────────────────────────────────────────────

    /// <summary>A template row entry: a component (with size and moments), or the row's gap.</summary>
    private readonly record struct Entry(ScreenItem? Item, ScreenItemSize Size, ScreenMoments? Moments);

    private static Entry C(ScreenItem item, ScreenItemSize size = ScreenItemSize.Medium, ScreenMoments? moments = null) => new(item, size, moments);

    private static readonly Entry Gap = new(null, ScreenItemSize.Medium, null);

    /// <summary>A layout from its two rows written left to right; a row with no gap has it at the end.</summary>
    private static ScreenLayout Build(Entry[] top, Entry[] bottom)
    {
        var layout = new ScreenLayout();
        foreach (var (row, entries) in new[] { (ScreenSlot.Top, top), (ScreenSlot.Bottom, bottom) })
        {
            var order = 0;
            var gap = -1;
            foreach (var entry in entries)
            {
                if (entry.Item is not { } item) { gap = order; continue; }
                layout.Items.Add(new ScreenLayoutItem
                {
                    Item = item, Slot = row, Order = order++, Size = entry.Size,
                    Moments = entry.Moments ?? ApplicableMoments(item),
                });
            }
            if (gap < 0) gap = order;
            if (row == ScreenSlot.Top) layout.TopGap = gap; else layout.BottomGap = gap;
        }
        return Normalise(layout);
    }

    /// <summary>The ready-made layouts, each normalized (every component listed; unlisted ones off).</summary>
    public static IReadOnlyList<ScreenLayoutTemplate> Templates { get; } =
    [
        new("classic", "Classic",
            "Singer and song top-left, guest QR top-right; lyric bar and marquee along the bottom.",
            Build(
                [C(ScreenItem.SingerName), C(ScreenItem.SongTitle), Gap,
                 C(ScreenItem.GuestQrCode, ScreenItemSize.Small, ScreenMoments.All & ~ScreenMoments.Singing), C(ScreenItem.BreakMusicCard)],
                [C(ScreenItem.LyricProgress), C(ScreenItem.Marquee)])),
        new("lyrics-first", "Lyrics first",
            "Almost nothing but the words: a thin lyric bar on top, the marquee and code only between singers.",
            Build(
                [C(ScreenItem.LyricProgress, ScreenItemSize.Small)],
                [C(ScreenItem.BreakMusicCard, ScreenItemSize.Small),
                 C(ScreenItem.Marquee, moments: ScreenMoments.BetweenSingers),
                 C(ScreenItem.GuestQrCode, ScreenItemSize.Small, ScreenMoments.BetweenSingers)])),
        new("stage", "Stage",
            "The singer is the show: their name big at the left of the top row, the marquee beside it.",
            Build(
                [C(ScreenItem.SingerName, ScreenItemSize.Large), C(ScreenItem.Marquee)],
                [C(ScreenItem.SongTitle), C(ScreenItem.LyricProgress, moments: ScreenMoments.Singing),
                 C(ScreenItem.GuestQrCode, ScreenItemSize.Small, ScreenMoments.BetweenSingers),
                 C(ScreenItem.BreakMusicCard)])),
        new("bar-tv", "Bar TV",
            "For a room where most people are not singing: who is next, how to join, and the logo, all the time.",
            Build(
                [C(ScreenItem.SongTitle, ScreenItemSize.Small), C(ScreenItem.LyricProgress, ScreenItemSize.Small), C(ScreenItem.VenueLogo, ScreenItemSize.Small)],
                [C(ScreenItem.UpNext), C(ScreenItem.BreakMusicCard), C(ScreenItem.Marquee), C(ScreenItem.GuestQrCode)])),
        new("join-in", "Join in",
            "Pushes guests to their phones: a large guest QR at the right of the bottom row all night.",
            Build(
                [C(ScreenItem.Marquee)],
                [C(ScreenItem.UpNext, ScreenItemSize.Small), C(ScreenItem.BreakMusicCard),
                 C(ScreenItem.LyricProgress, ScreenItemSize.Small), C(ScreenItem.GuestQrCode, ScreenItemSize.Large)])),
    ];
}
