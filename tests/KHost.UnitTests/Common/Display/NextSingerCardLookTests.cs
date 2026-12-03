using KHost.Abstractions.Models;
using KHost.Common.Display;

namespace KHost.UnitTests.Common.Display;

/// <summary>The "Up next" card's look as a screen reads it.</summary>
public class NextSingerCardLookTests
{
    /// <summary>A venue that never set any of it, or no venue at all, draws the card as it always was.</summary>
    [Fact]
    public void Resolve_NothingSet_IsTheCardsOwnLook()
    {
        var expected = new NextSingerCardLook
        {
            PanelOpacity = 62, PanelBlur = "off", PanelEdge = "none", WordEdge = "none", FullStrengthLines = false, NameSize = "medium",
        };

        Assert.Equal(expected, NextSingerCardLook.Resolve(new Venue.VenueSettings()));
        Assert.Equal(expected, NextSingerCardLook.Resolve(null));
    }

    [Fact]
    public void Resolve_EveryChoice_AsTheWordTheScreenReads()
    {
        var look = NextSingerCardLook.Resolve(new Venue.VenueSettings
        {
            NextSingerPanelOpacity = 90,
            NextSingerPanelBlur = NextSingerPanelBlur.Strong,
            NextSingerPanelEdge = NextSingerPanelEdge.Thin,
            NextSingerWordEdge = NextSingerWordEdge.Glow,
            NextSingerFullStrengthLines = true,
            NextSingerNameSize = NextSingerNameSize.Large,
        });

        Assert.Equal(new NextSingerCardLook
        {
            PanelOpacity = 90, PanelBlur = "strong", PanelEdge = "thin", WordEdge = "glow", FullStrengthLines = true, NameSize = "large",
        }, look);
    }

    /// <summary>A hand-edited database can hold anything; the screen still gets something it can draw.</summary>
    [Fact]
    public void Resolve_OutOfRange_IsClampedOrTheCardsOwn()
    {
        var look = NextSingerCardLook.Resolve(new Venue.VenueSettings
        {
            NextSingerPanelOpacity = 250,
            NextSingerWordEdge = (NextSingerWordEdge)42,
        });

        Assert.Equal(100, look.PanelOpacity);
        Assert.Equal("none", look.WordEdge);
    }

    /// <summary>The panel's edge follows the theme's text and the words' edge its shadow, until the
    /// venue sets its own.</summary>
    [Fact]
    public void EdgeColours_FollowTheTheme_UntilSet()
    {
        var settings = new Venue.VenueSettings { ThemeTextColor = "#eeeeee", ThemeShadowColor = "#111111" };
        var themed = settings.ResolveScreenColours();
        Assert.Equal(("#eeeeee", "#111111"), (themed.NextSingerPanelEdge, themed.NextSingerWordEdge));

        settings.NextSingerPanelEdgeColor = "#FF0000";
        settings.NextSingerWordEdgeColor = "#00ff00";
        var own = settings.ResolveScreenColours();
        Assert.Equal(("#ff0000", "#00ff00"), (own.NextSingerPanelEdge, own.NextSingerWordEdge));
    }
}
