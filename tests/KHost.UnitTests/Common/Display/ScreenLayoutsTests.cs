using KHost.Abstractions.Models;
using KHost.Common.Display;

namespace KHost.UnitTests.Common.Display;

/// <summary>The rules every screen layout follows: two rows of components ordered left to right, a
/// venue's layout read whole, the older settings it stands in for, and the templates.</summary>
public class ScreenLayoutsTests
{
    private static ScreenLayoutItem At(ScreenItem item, ScreenSlot row, int order = 0, ScreenMoments? moments = null, ScreenItemSize size = ScreenItemSize.Medium)
        => new() { Item = item, Slot = row, Order = order, Size = size, Moments = moments ?? ScreenLayouts.ApplicableMoments(item) };

    private static ScreenLayout Layout(int topGap, int bottomGap, params ScreenLayoutItem[] items)
        => ScreenLayouts.Normalise(new ScreenLayout { Items = [.. items], TopGap = topGap, BottomGap = bottomGap });

    private static IEnumerable<ScreenItem> RowOf(ScreenLayout layout, ScreenSlot row) => layout.Row(row).Select(e => e.Item);

    // --- the components ---

    [Fact]
    public void Items_AreEveryComponentDescribed_InTheEditorsOrder()
    {
        Assert.Equal(ScreenComponents.All.Select(c => c.Item), ScreenLayouts.Items);
        Assert.Equal(Enum.GetValues<ScreenItem>().Order(), ScreenLayouts.Items.Order());
    }

    [Fact]
    public void Components_EachHasOneUniqueKey_FoundByIt()
    {
        Assert.Equal(ScreenComponents.All.Count, ScreenComponents.All.Select(c => c.Key).Distinct().Count());
        Assert.All(ScreenComponents.All, c => Assert.Same(c, ScreenComponents.FromKey(c.Key)));
        Assert.Null(ScreenComponents.FromKey("nothing-like-it"));
    }

    [Fact]
    public void Bands_AreTheMarqueeAndTheLyricBar()
    {
        Assert.Equal([ScreenItem.Marquee, ScreenItem.LyricProgress], ScreenLayouts.Items.Where(ScreenLayouts.IsBand));
    }

    // --- reading a venue's layout ---

    [Fact]
    public void Resolve_NoVenue_PlacesNothing()
    {
        var layout = ScreenLayouts.Resolve(null);

        Assert.Equal(ScreenLayouts.Items, layout.Items.Select(i => i.Item));
        Assert.All(layout.Items, item => Assert.Equal(ScreenSlot.Off, item.Slot));
        Assert.Equal((0, 0), (layout.TopGap, layout.BottomGap));
    }

    /// <summary>A venue that never saved a layout looks as it did: a left corner before the row's
    /// bands, a right one after; the marquee on the screen's edge of the stack (first in the top
    /// row), and nothing new switched on.</summary>
    [Fact]
    public void Resolve_NoSavedLayout_ComesFromTheOlderSettings()
    {
        var layout = ScreenLayouts.Resolve(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueePosition = MarqueePosition.Top,
            MarqueeHideDuringSong = true,
            QrCodeCorner = OverlayCorner.TopLeft,
            QrCodeSize = QrCodeSize.ExtraLarge,
            BreakMusicCardEnabled = true,
            BreakMusicCardCorner = OverlayCorner.TopRight,
            LyricProgressPosition = LyricProgressPosition.Top,
            LyricProgressSize = LyricProgressSize.Small,
        });

        Assert.Equal([ScreenItem.GuestQrCode, ScreenItem.Marquee, ScreenItem.LyricProgress, ScreenItem.BreakMusicCard], RowOf(layout, ScreenSlot.Top));
        Assert.Empty(layout.Row(ScreenSlot.Bottom));
        Assert.Equal(1, layout.TopGap);

        Assert.Equal(ScreenMoments.BetweenSingers, layout.Find(ScreenItem.Marquee).Moments);
        Assert.Equal((ScreenItemSize.ExtraLarge, ScreenMoments.All),
            (layout.Find(ScreenItem.GuestQrCode).Size, layout.Find(ScreenItem.GuestQrCode).Moments));
        Assert.Equal(ScreenMoments.BetweenSingers, layout.Find(ScreenItem.BreakMusicCard).Moments);
        Assert.Equal(ScreenItemSize.Small, layout.Find(ScreenItem.LyricProgress).Size);
        Assert.All(new[] { ScreenItem.SongTitle, ScreenItem.SingerName, ScreenItem.UpNext, ScreenItem.VenueLogo },
            item => Assert.Equal(ScreenSlot.Off, layout.Find(item).Slot));
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>In the bottom row the marquee is last in the stack, on the screen's edge, with the
    /// lyric bar above it.</summary>
    [Fact]
    public void FromLegacy_BottomRow_PutsTheMarqueeOnTheEdge_AndTheCornersEitherSide()
    {
        var layout = ScreenLayouts.FromLegacy(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            BreakMusicCardEnabled = true,
            BreakMusicCardCorner = OverlayCorner.BottomLeft,
            QrCodeCorner = OverlayCorner.BottomRight,
        });

        Assert.Equal([ScreenItem.BreakMusicCard, ScreenItem.LyricProgress, ScreenItem.Marquee, ScreenItem.GuestQrCode], RowOf(layout, ScreenSlot.Bottom));
        Assert.Equal(1, layout.BottomGap);
        Assert.Equal(OverlayCorner.BottomLeft, layout.CornerOf(ScreenItem.BreakMusicCard));
        Assert.Equal(OverlayCorner.BottomRight, layout.CornerOf(ScreenItem.GuestQrCode));
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>Two in one corner: the code sits nearer the screen's edge, as it did.</summary>
    [Theory]
    [InlineData(OverlayCorner.TopLeft, new[] { ScreenItem.GuestQrCode, ScreenItem.BreakMusicCard }, 2)]
    [InlineData(OverlayCorner.TopRight, new[] { ScreenItem.BreakMusicCard, ScreenItem.GuestQrCode }, 0)]
    public void FromLegacy_TwoInOneCorner_TheCodeSitsNearerTheEdge(OverlayCorner corner, ScreenItem[] row, int gap)
    {
        var layout = ScreenLayouts.FromLegacy(new Venue.VenueSettings
        {
            QrCodeCorner = corner,
            BreakMusicCardEnabled = true,
            BreakMusicCardCorner = corner,
        });

        Assert.Equal(row, RowOf(layout, ScreenSlot.Top));
        Assert.Equal(gap, layout.TopGap);
        Assert.Equal(corner, layout.CornerOf(ScreenItem.GuestQrCode));
        Assert.Equal(corner, layout.CornerOf(ScreenItem.BreakMusicCard));
    }

    [Fact]
    public void Resolve_OlderSettingsLeftUnset_KeepTodaysDefaults()
    {
        var layout = ScreenLayouts.Resolve(new Venue.VenueSettings());

        Assert.Equal(ScreenSlot.Off, layout.Find(ScreenItem.Marquee).Slot);
        Assert.Equal(ScreenSlot.Off, layout.Find(ScreenItem.BreakMusicCard).Slot);
        Assert.Equal([ScreenItem.LyricProgress, ScreenItem.GuestQrCode], RowOf(layout, ScreenSlot.Bottom));
        Assert.Equal(OverlayCorner.BottomRight, layout.CornerOf(ScreenItem.GuestQrCode));
    }

    /// <summary>A saved layout is read as saved, tidied: a row that does not exist, moments it has
    /// nothing for, a duplicate, and a component missing from an older save.</summary>
    [Fact]
    public void Resolve_SavedLayout_IsNormalized()
    {
        var layout = ScreenLayouts.Resolve(new Venue.VenueSettings
        {
            MarqueeEnabled = true, // ignored: the saved layout wins
            ScreenLayout = new ScreenLayout
            {
                Items =
                [
                    new() { Item = ScreenItem.Marquee, Slot = (ScreenSlot)7, Moments = ScreenMoments.All },
                    new() { Item = ScreenItem.BreakMusicCard, Slot = ScreenSlot.Bottom, Moments = ScreenMoments.All },
                    new() { Item = ScreenItem.BreakMusicCard, Slot = ScreenSlot.Top, Moments = ScreenMoments.All },
                ],
            },
        });

        Assert.Equal(ScreenLayouts.Items, layout.Items.Select(i => i.Item));
        Assert.Equal(ScreenSlot.Off, layout.Find(ScreenItem.Marquee).Slot);
        Assert.Equal((ScreenSlot.Bottom, ScreenMoments.BetweenSingers),
            (layout.Find(ScreenItem.BreakMusicCard).Slot, layout.Find(ScreenItem.BreakMusicCard).Moments));
        // Never placed: shows whenever it has anything to, so placing it later needs no second click.
        Assert.Equal(ScreenLayouts.ApplicableMoments(ScreenItem.UpNext), layout.Find(ScreenItem.UpNext).Moments);
    }

    // --- normalizing ---

    /// <summary>Each row's order is renumbered from 0, the saved order kept and ties broken by the
    /// components' own order; a component that is off has no place.</summary>
    [Fact]
    public void Normalise_RenumbersEachRowFromZero_KeepingTheSavedOrder()
    {
        var layout = Layout(0, 0,
            At(ScreenItem.VenueLogo, ScreenSlot.Top, order: 9),
            At(ScreenItem.SingerName, ScreenSlot.Top, order: 5),
            At(ScreenItem.SongTitle, ScreenSlot.Top, order: 5),
            At(ScreenItem.UpNext, ScreenSlot.Bottom, order: 3),
            At(ScreenItem.GuestQrCode, ScreenSlot.Off, order: 4));

        Assert.Equal([ScreenItem.SongTitle, ScreenItem.SingerName, ScreenItem.VenueLogo], RowOf(layout, ScreenSlot.Top));
        Assert.Equal([0, 1, 2], layout.Row(ScreenSlot.Top).Select(e => e.Order));
        Assert.Equal(0, layout.Find(ScreenItem.UpNext).Order);
        Assert.Equal(0, layout.Find(ScreenItem.GuestQrCode).Order);
    }

    [Theory]
    [InlineData(5, -3, 2, 0)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(0, 2, 0, 1)]
    public void Normalise_HoldsEachGapWithinItsRow(int topGap, int bottomGap, int topHeld, int bottomHeld)
    {
        var layout = Layout(topGap, bottomGap,
            At(ScreenItem.SingerName, ScreenSlot.Top),
            At(ScreenItem.SongTitle, ScreenSlot.Top, order: 1),
            At(ScreenItem.UpNext, ScreenSlot.Bottom));

        Assert.Equal((topHeld, bottomHeld), (layout.TopGap, layout.BottomGap));
    }

    [Fact]
    public void Normalise_TheMarquee_HasNoSizeOfItsOwn()
    {
        var layout = Layout(0, 0, At(ScreenItem.Marquee, ScreenSlot.Bottom, size: ScreenItemSize.Large));

        Assert.Equal(ScreenItemSize.Medium, layout.Find(ScreenItem.Marquee).Size);
    }

    [Fact]
    public void Normalise_IsStable()
    {
        var once = ScreenLayouts.Resolve(new Venue.VenueSettings { MarqueeEnabled = true, BreakMusicCardEnabled = true });

        Assert.True(once.SameAs(ScreenLayouts.Normalise(once)));
    }

    // --- sides and corners ---

    /// <summary>In a row with a band, the band splits it: before the first band is left.</summary>
    [Fact]
    public void SideOf_ARowWithABand_SplitsAtTheFirstBand()
    {
        var layout = Layout(3, 0,
            At(ScreenItem.SingerName, ScreenSlot.Top, 0),
            At(ScreenItem.Marquee, ScreenSlot.Top, 1),
            At(ScreenItem.GuestQrCode, ScreenSlot.Top, 2),
            At(ScreenItem.VenueLogo, ScreenSlot.Top, 3));

        Assert.Equal(ScreenRowSide.Left, layout.SideOf(ScreenItem.SingerName));
        // The gap does nothing beside a band.
        Assert.Equal(ScreenRowSide.Right, layout.SideOf(ScreenItem.GuestQrCode));
        Assert.Equal(OverlayCorner.TopRight, layout.CornerOf(ScreenItem.VenueLogo));
    }

    /// <summary>With no band, the gap splits it: before the gap is left.</summary>
    [Fact]
    public void SideOf_ARowWithNoBand_SplitsAtTheGap()
    {
        var layout = Layout(0, 1,
            At(ScreenItem.UpNext, ScreenSlot.Bottom, 0),
            At(ScreenItem.GuestQrCode, ScreenSlot.Bottom, 1));

        Assert.Equal(ScreenRowSide.Left, layout.SideOf(ScreenItem.UpNext));
        Assert.Equal(ScreenRowSide.Right, layout.SideOf(ScreenItem.GuestQrCode));
        Assert.Equal(OverlayCorner.BottomLeft, layout.CornerOf(ScreenItem.UpNext));
        Assert.Equal(OverlayCorner.BottomRight, layout.CornerOf(ScreenItem.GuestQrCode));
    }

    [Fact]
    public void SideOf_OffOrMissing_IsNull()
    {
        var layout = Layout(0, 0, At(ScreenItem.UpNext, ScreenSlot.Bottom));

        Assert.Null(layout.SideOf(ScreenItem.GuestQrCode));
        Assert.Null(layout.CornerOf(ScreenItem.GuestQrCode));
        Assert.Null(new ScreenLayout().CornerOf(ScreenItem.UpNext));
    }

    [Fact]
    public void Row_AndGapOf_ReadEachRow()
    {
        var layout = Layout(1, 0,
            At(ScreenItem.SongTitle, ScreenSlot.Top, 1),
            At(ScreenItem.SingerName, ScreenSlot.Top, 0),
            At(ScreenItem.UpNext, ScreenSlot.Bottom));

        Assert.Equal([ScreenItem.SingerName, ScreenItem.SongTitle], RowOf(layout, ScreenSlot.Top));
        Assert.Equal([ScreenItem.UpNext], RowOf(layout, ScreenSlot.Bottom));
        Assert.Equal((1, 0), (layout.GapOf(ScreenSlot.Top), layout.GapOf(ScreenSlot.Bottom)));
    }

    // --- the older settings ---

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>The older settings mirror a saved layout, so a display that only reads them agrees.</summary>
    [Fact]
    public void WriteLegacy_MirrorsTheLayoutIntoTheOlderSettings()
    {
        var settings = new Venue.VenueSettings();
        var layout = Layout(0, 1,
            At(ScreenItem.Marquee, ScreenSlot.Top, 0, ScreenMoments.BetweenSingers),
            At(ScreenItem.LyricProgress, ScreenSlot.Top, 1, ScreenMoments.Singing, ScreenItemSize.ExtraLarge),
            At(ScreenItem.GuestQrCode, ScreenSlot.Top, 2, ScreenMoments.Singing, ScreenItemSize.Small),
            At(ScreenItem.BreakMusicCard, ScreenSlot.Bottom, 0, ScreenMoments.BetweenSingers));

        ScreenLayouts.WriteLegacy(settings, layout);

        Assert.Equal((true, MarqueePosition.Top, true),
            (settings.MarqueeEnabled, settings.MarqueePosition, settings.MarqueeHideDuringSong));
        Assert.Equal((LyricProgressPosition.Top, LyricProgressSize.Large), (settings.LyricProgressPosition, settings.LyricProgressSize));
        Assert.Equal((OverlayCorner.TopRight, QrCodeSize.Small, false),
            (settings.QrCodeCorner, settings.QrCodeSize, settings.QrCodeHideDuringSong));
        Assert.Equal((true, OverlayCorner.BottomLeft), (settings.BreakMusicCardEnabled, settings.BreakMusicCardCorner));
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>The code's corner is its row and its side of the row.</summary>
    [Theory]
    [InlineData(ScreenSlot.Top, 0, OverlayCorner.TopLeft)]
    [InlineData(ScreenSlot.Top, 1, OverlayCorner.TopRight)]
    [InlineData(ScreenSlot.Bottom, 0, OverlayCorner.BottomLeft)]
    [InlineData(ScreenSlot.Bottom, 1, OverlayCorner.BottomRight)]
    public void WriteLegacy_TheCodesCorner_IsItsRowAndSide(ScreenSlot row, int order, OverlayCorner corner)
    {
        var settings = new Venue.VenueSettings();
        // A band at place 0 or 1 puts the code after or before it.
        var layout = Layout(0, 0,
            At(ScreenItem.Marquee, row, 1 - order),
            At(ScreenItem.GuestQrCode, row, order));

        ScreenLayouts.WriteLegacy(settings, layout);

        Assert.Equal(corner, settings.QrCodeCorner);
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>A component off keeps its older corner: there is no side to read.</summary>
    [Fact]
    public void WriteLegacy_TheCardOff_TurnsItOffAndKeepsItsCorner()
    {
        var settings = new Venue.VenueSettings { BreakMusicCardEnabled = true, BreakMusicCardCorner = OverlayCorner.TopLeft };

        ScreenLayouts.WriteLegacy(settings, Layout(0, 0));

        Assert.Equal((false, OverlayCorner.TopLeft), (settings.BreakMusicCardEnabled, settings.BreakMusicCardCorner));
        Assert.False(settings.MarqueeEnabled);
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>Reading the older settings and writing them back changes nothing a venue had chosen.</summary>
    [Theory]
    [InlineData(OverlayCorner.TopLeft, OverlayCorner.BottomLeft, MarqueePosition.Bottom, LyricProgressPosition.Top)]
    [InlineData(OverlayCorner.BottomRight, OverlayCorner.TopRight, MarqueePosition.Top, LyricProgressPosition.Bottom)]
    [InlineData(OverlayCorner.BottomLeft, OverlayCorner.BottomLeft, MarqueePosition.Bottom, LyricProgressPosition.Bottom)]
    [InlineData(OverlayCorner.TopRight, OverlayCorner.TopLeft, MarqueePosition.Top, LyricProgressPosition.Top)]
    public void WriteLegacy_OfTheLayoutTheOlderSettingsDescribe_KeepsThem(
        OverlayCorner qrCorner, OverlayCorner cardCorner, MarqueePosition marquee, LyricProgressPosition progress)
    {
        var settings = new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueePosition = marquee,
            MarqueeHideDuringSong = true,
            QrCodeCorner = qrCorner,
            QrCodeSize = QrCodeSize.Large,
            QrCodeHideDuringSong = true,
            BreakMusicCardEnabled = true,
            BreakMusicCardCorner = cardCorner,
            LyricProgressPosition = progress,
            LyricProgressSize = LyricProgressSize.Large,
        };

        var copy = new Venue.VenueSettings();
        ScreenLayouts.WriteLegacy(copy, ScreenLayouts.FromLegacy(settings));

        Assert.Equal(
            (settings.MarqueeEnabled, settings.MarqueePosition, settings.MarqueeHideDuringSong, settings.QrCodeCorner,
                settings.QrCodeSize, settings.QrCodeHideDuringSong, settings.BreakMusicCardEnabled, settings.BreakMusicCardCorner,
                settings.LyricProgressPosition, settings.LyricProgressSize),
            (copy.MarqueeEnabled, copy.MarqueePosition, copy.MarqueeHideDuringSong, copy.QrCodeCorner,
                copy.QrCodeSize, copy.QrCodeHideDuringSong, copy.BreakMusicCardEnabled, copy.BreakMusicCardCorner,
                copy.LyricProgressPosition, copy.LyricProgressSize));
    }

    // --- the host logo, newer than every layout saved before it ---

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>A venue that never saved a layout, a new venue and no venue: the host logo is off.</summary>
    [Fact]
    public void HostLogo_IsOff_InEveryDefaultLayout()
    {
        Assert.Equal(ScreenSlot.Off, ScreenLayouts.Resolve(null).Find(ScreenItem.HostLogo).Slot);
        Assert.Equal(ScreenSlot.Off, ScreenLayouts.Resolve(new Venue.VenueSettings()).Find(ScreenItem.HostLogo).Slot);
        Assert.Equal(ScreenSlot.Off, ScreenLayouts.FromLegacy(new Venue.VenueSettings { MarqueeEnabled = true, BreakMusicCardEnabled = true }).Find(ScreenItem.HostLogo).Slot);
    }

    [Fact]
    public void HostLogo_IsOff_InEveryTemplate()
        => Assert.All(ScreenLayouts.Templates, template => Assert.Equal(ScreenSlot.Off, template.Layout.Find(ScreenItem.HostLogo).Slot));

    /// <summary>A layout saved before the host logo existed has no entry for it: it reads as off, and
    /// everything the venue placed stays where it was.</summary>
    [Fact]
    public void HostLogo_ALayoutSavedBeforeIt_ReadsItAsOff_AndKeepsTheRest()
    {
        var saved = new ScreenLayout
        {
            Items =
            [
                At(ScreenItem.SingerName, ScreenSlot.Top, 0),
                At(ScreenItem.VenueLogo, ScreenSlot.Top, 1, size: ScreenItemSize.Small),
                At(ScreenItem.Marquee, ScreenSlot.Bottom, 0),
            ],
            TopGap = 1,
        };

        var layout = ScreenLayouts.Resolve(new Venue.VenueSettings { ScreenLayout = saved });

        var host = layout.Find(ScreenItem.HostLogo);
        Assert.Equal(ScreenSlot.Off, host.Slot);
        // Placed later, it shows whenever it has a picture, as any component never placed does.
        Assert.Equal(ScreenMoments.All, host.Moments);
        Assert.Equal([ScreenItem.SingerName, ScreenItem.VenueLogo], RowOf(layout, ScreenSlot.Top));
        Assert.Equal(ScreenItemSize.Small, layout.Find(ScreenItem.VenueLogo).Size);
        Assert.Equal([ScreenItem.Marquee], RowOf(layout, ScreenSlot.Bottom));
        Assert.True(layout.SameAs(saved));
    }

    // --- templates ---

    [Fact]
    public void Templates_AreWholeAndTidy()
    {
        Assert.NotEmpty(ScreenLayouts.Templates);
        Assert.Equal(ScreenLayouts.Templates.Count, ScreenLayouts.Templates.Select(t => t.Id).Distinct().Count());

        Assert.All(ScreenLayouts.Templates, template =>
        {
            Assert.False(string.IsNullOrWhiteSpace(template.Name));
            Assert.False(string.IsNullOrWhiteSpace(template.Description));
            Assert.Equal(ScreenLayouts.Items, template.Layout.Items.Select(i => i.Item));
            Assert.True(template.Layout.SameAs(ScreenLayouts.Normalise(template.Layout)), template.Name);

            foreach (var row in ScreenLayouts.Rows)
                Assert.Equal(Enumerable.Range(0, template.Layout.Row(row).Count), template.Layout.Row(row).Select(e => e.Order));
        });
    }

    /// <summary>Every template has both bands somewhere, each placed component shows at some moment,
    /// and a row with no band keeps its gap within the row.</summary>
    [Fact]
    public void Templates_PlaceTheBandsAndSensibleGaps()
    {
        Assert.All(ScreenLayouts.Templates, template =>
        {
            Assert.NotEqual(ScreenSlot.Off, template.Layout.Find(ScreenItem.Marquee).Slot);
            Assert.NotEqual(ScreenSlot.Off, template.Layout.Find(ScreenItem.LyricProgress).Slot);

            Assert.All(template.Layout.Items.Where(e => e.Slot != ScreenSlot.Off), e =>
                Assert.True(e.Moments != ScreenMoments.None, $"{template.Name}: {e.Item} shows at no moment"));

            foreach (var row in ScreenLayouts.Rows)
                Assert.InRange(template.Layout.GapOf(row), 0, template.Layout.Row(row).Count);
        });
    }

    [Fact]
    public void Templates_Classic_PutsTheSingerLeftAndTheCodeRightOfTheTopRow()
    {
        var classic = ScreenLayouts.Templates.Single(t => t.Id == "classic").Layout;

        Assert.Equal(2, classic.TopGap);
        Assert.Equal(OverlayCorner.TopLeft, classic.CornerOf(ScreenItem.SingerName));
        Assert.Equal(OverlayCorner.TopRight, classic.CornerOf(ScreenItem.GuestQrCode));
        Assert.Equal([ScreenItem.LyricProgress, ScreenItem.Marquee], RowOf(classic, ScreenSlot.Bottom));
    }

    // --- copies and comparison ---

    [Fact]
    public void Copy_IsIndependentOfTheOriginal()
    {
        var original = ScreenLayouts.Templates[0].Layout;
        var copy = original.Copy();

        Assert.True(copy.SameAs(original));

        copy.Find(ScreenItem.Marquee).Slot = ScreenSlot.Off;
        copy.TopGap = 0;

        Assert.NotEqual(ScreenSlot.Off, original.Find(ScreenItem.Marquee).Slot);
        Assert.NotEqual(0, original.TopGap);
        Assert.False(copy.SameAs(original));
    }

    [Fact]
    public void SameAs_ComparesOrder()
    {
        var a = Layout(0, 0, At(ScreenItem.SingerName, ScreenSlot.Top, 0), At(ScreenItem.SongTitle, ScreenSlot.Top, 1));
        var b = Layout(0, 0, At(ScreenItem.SingerName, ScreenSlot.Top, 1), At(ScreenItem.SongTitle, ScreenSlot.Top, 0));

        Assert.False(a.SameAs(b));
        Assert.True(a.SameAs(a.Copy()));
    }

    [Fact]
    public void SameAs_ComparesEachRowsGap()
    {
        ScreenLayout WithGaps(int top, int bottom) => Layout(top, bottom,
            At(ScreenItem.SingerName, ScreenSlot.Top), At(ScreenItem.UpNext, ScreenSlot.Bottom));

        Assert.False(WithGaps(0, 0).SameAs(WithGaps(1, 0)));
        Assert.False(WithGaps(0, 0).SameAs(WithGaps(0, 1)));
        Assert.True(WithGaps(1, 1).SameAs(WithGaps(1, 1)));
    }

    /// <summary>Compared tidied: an order that renumbers to the same places is the same layout.</summary>
    [Fact]
    public void SameAs_ReadsBothTidied()
    {
        var saved = new ScreenLayout { Items = [At(ScreenItem.SingerName, ScreenSlot.Top, 7), At(ScreenItem.SongTitle, ScreenSlot.Top, 9)] };
        var tidy = new ScreenLayout { Items = [At(ScreenItem.SingerName, ScreenSlot.Top, 0), At(ScreenItem.SongTitle, ScreenSlot.Top, 1)] };

        Assert.True(saved.SameAs(tidy));
    }

    [Fact]
    public void ShowsAt_NeedsAPlaceAndTheMoment()
    {
        var layout = Layout(0, 0,
            At(ScreenItem.SongTitle, ScreenSlot.Top, moments: ScreenMoments.Singing),
            At(ScreenItem.UpNext, ScreenSlot.Off, moments: ScreenMoments.Singing));

        Assert.True(layout.ShowsAt(ScreenItem.SongTitle, ScreenMoments.Singing));
        Assert.False(layout.ShowsAt(ScreenItem.SongTitle, ScreenMoments.BetweenSingers));
        Assert.False(layout.ShowsAt(ScreenItem.UpNext, ScreenMoments.Singing));
    }

    /// <summary>A song was once three moments (intro 2, words 4, outro 8). A layout saved then reads
    /// any of them as Singing, the whole song, and keeps its other moments.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(2 | 4 | 8)]
    public void Normalise_SavedWithAPartOfTheSong_ReadsAsSinging(int saved)
    {
        var layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items = [At(ScreenItem.GuestQrCode, ScreenSlot.Top, moments: (ScreenMoments)saved | ScreenMoments.BetweenSingers)],
        });

        Assert.Equal(ScreenMoments.All, layout.Find(ScreenItem.GuestQrCode).Moments);
    }

    /// <summary>Break music (16) was once its own moment; a layout saved with it reads it as
    /// BetweenSingers, which now covers it.</summary>
    [Theory]
    [InlineData(16, ScreenMoments.BetweenSingers)]
    [InlineData(4 | 16, ScreenMoments.All)]
    [InlineData(1 | 16, ScreenMoments.BetweenSingers)]
    public void Normalise_SavedWithBreakMusic_ReadsAsBetweenSingers(int saved, ScreenMoments expected)
    {
        var layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items = [At(ScreenItem.GuestQrCode, ScreenSlot.Top, moments: (ScreenMoments)saved)],
        });

        Assert.Equal(expected, layout.Find(ScreenItem.GuestQrCode).Moments);
    }

    [Fact]
    public void Normalise_AnOldAll_IsTheNewAll()
    {
        var layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items = [At(ScreenItem.Marquee, ScreenSlot.Bottom, moments: (ScreenMoments)31)],
        });

        Assert.Equal(ScreenMoments.All, layout.Find(ScreenItem.Marquee).Moments);
    }

    // --- edge margins ---

    private static (double? Top, double? Bottom, double? Left, double? Right) Margins(ScreenLayout layout)
        => (layout.MarginTop, layout.MarginBottom, layout.MarginLeft, layout.MarginRight);

    [Fact]
    public void Resolve_ALayoutSavedBeforeEdgesHadTheirOwn_TakesTheVenuesSingleMarginOnEvery()
    {
        var settings = new Venue.VenueSettings { QrCodeOffset = 5.1, ScreenLayout = new ScreenLayout { MarginBottom = 2 } };

        Assert.Equal((5.1, 2.0, 5.1, 5.1), Margins(ScreenLayouts.Resolve(settings)));
    }

    [Fact]
    public void Resolve_AVenueThatSetNoMargin_HasZeroOnEveryEdge()
    {
        Assert.Equal((0.0, 0.0, 0.0, 0.0), Margins(ScreenLayouts.Resolve(new Venue.VenueSettings())));
    }

    [Fact]
    public void Normalise_KeepsAnUnsetMarginUnset_AndHoldsASetOneInRange()
    {
        var layout = ScreenLayouts.Normalise(new ScreenLayout { MarginTop = -3, MarginBottom = 45, MarginLeft = double.NaN });

        Assert.Equal((0.0, ScreenLayouts.MaxEdgeMargin, null, null), Margins(layout));
    }

    /// <summary>A template places components and leaves the margins to the venue, so a layout made
    /// from one still reads as it whatever its margins; a margin moved is a change of its own.</summary>
    [Fact]
    public void SameMarginsAs_AMarginMoved_IsAChange_WhilePlacementStaysTheSame()
    {
        var a = Layout(0, 0, At(ScreenItem.Marquee, ScreenSlot.Top));
        var b = a.Copy();
        b.MarginBottom = 5.1;

        Assert.True(a.SameAs(b));
        Assert.False(a.SameMarginsAs(b));
        Assert.True(b.SameMarginsAs(b.Copy()), "a copy carries its margins");
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    [Theory]
    [InlineData(OverlayCorner.TopLeft, 9.0)]
    [InlineData(OverlayCorner.TopRight, 9.0)]
    [InlineData(OverlayCorner.BottomLeft, 5.1)]
    [InlineData(OverlayCorner.BottomRight, 7.0)]
    public void CornerMargin_IsTheLargerOfTheTwoEdgesAtTheComponentsCorner(OverlayCorner corner, double expected)
    {
        var layout = ScreenLayouts.FromLegacy(new Venue.VenueSettings { QrCodeCorner = corner });
        (layout.MarginTop, layout.MarginBottom, layout.MarginLeft, layout.MarginRight) = (9, 5.1, 1, 7);

        Assert.Equal(expected, layout.CornerMargin(ScreenItem.GuestQrCode));
    }

    [Fact]
    public void CornerMargin_AComponentThatIsOff_HasNone()
    {
        var layout = Layout(0, 0, At(ScreenItem.Marquee, ScreenSlot.Top));
        layout.MarginTop = 4;

        Assert.Null(layout.CornerMargin(ScreenItem.GuestQrCode));
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    [Fact]
    public void WriteLegacy_TheQrCodesOldOffset_FollowsItsCornersMargin()
    {
        var settings = new Venue.VenueSettings { QrCodeOffset = 1.5 };
        var layout = ScreenLayouts.FromLegacy(new Venue.VenueSettings { QrCodeCorner = OverlayCorner.BottomLeft });
        (layout.MarginTop, layout.MarginBottom, layout.MarginLeft, layout.MarginRight) = (0, 5.1, 1, 1);

        ScreenLayouts.WriteLegacy(settings, layout);

        Assert.Equal(5.1, settings.QrCodeOffset);
    }
}
