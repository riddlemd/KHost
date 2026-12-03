using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>What the local screen is told about the whole picture, rather than any one component:
/// the venue's colours, where every component goes, and the moment of the night. Decides the look;
/// sends nothing. Each component's own content is its source's (<c>Components/</c>).</summary>
internal static class ScreenOverlayBuilders
{
    /// <summary>Almost flush, as a percent of the shorter side: overscan crops a flush edge.</summary>
    internal const double DefaultEdgeMargin = 0.2;

    /// <summary>The venue's colours for everything drawn besides the marquee; every one null, the
    /// screen's own, with no venue selected.</summary>
    internal static SetScreenThemeCommand BuildScreenTheme(Venue.VenueSettings? settings)
    {
        if (settings is null) return new SetScreenThemeCommand();

        var colours = settings.ResolveScreenColours();
        var card = NextSingerCardLook.Resolve(settings);
        return new SetScreenThemeCommand
        {
            Background = colours.Background,
            LyricsSung = colours.LyricsSung,
            LyricsUnsung = colours.LyricsUnsung,
            LyricsOutline = colours.LyricsOutline,
            IntroText = colours.IntroText,
            IntroOutline = colours.IntroOutline,
            NextSingerText = colours.NextSingerText,
            NextSingerName = colours.NextSingerName,
            NextSingerPanel = colours.NextSingerPanel,
            NextSingerPanelEdgeColour = colours.NextSingerPanelEdge,
            NextSingerWordEdgeColour = colours.NextSingerWordEdge,
            NextSingerPanelOpacity = card.PanelOpacity,
            NextSingerPanelBlur = card.PanelBlur,
            NextSingerPanelEdge = card.PanelEdge,
            NextSingerWordEdge = card.WordEdge,
            NextSingerFullStrengthLines = card.FullStrengthLines,
            NextSingerNameSize = card.NameSize,
            BreakMusicCardText = colours.BreakMusicCardText,
            BreakMusicCardBackground = colours.BreakMusicCardBackground,
            QrCodeFrame = colours.QrCodeFrame,
            QrCodeCaption = colours.QrCodeCaption,
        };
    }

    /// <summary>The layout as the screen places it: every component listed with its row and place in
    /// it, each row's gap, and the rows' inset from the edges.</summary>
    /// <remarks>Each edge's inset is the layout's own (percent of the shorter side), or the venue's
    /// single older edge margin for a layout saved before edges had their own; zero or unset is the
    /// screen's default. The draft carries its own, so a margin shows on screen before Save.</remarks>
    internal static SetScreenLayoutCommand BuildScreenLayout(Venue.VenueSettings? settings, ScreenLayout layout, bool draft = false)
    {
        var resolved = ScreenLayouts.Normalise(layout);
        return new SetScreenLayoutCommand
        {
            Items =
            [
                .. resolved.Items.Select(item => new ScreenLayoutPlacement
                {
                    Item = item.Item,
                    Slot = item.Slot,
                    Order = item.Order,
                    Size = item.Size,
                    Moments = item.Moments,
                }),
            ],
            TopGap = resolved.TopGap,
            BottomGap = resolved.BottomGap,
            MarginTop = EdgeMargin(resolved.MarginTop, settings),
            MarginBottom = EdgeMargin(resolved.MarginBottom, settings),
            MarginLeft = EdgeMargin(resolved.MarginLeft, settings),
            MarginRight = EdgeMargin(resolved.MarginRight, settings),
            Draft = draft,
        };
    }

    // An edge the layout never set takes the venue's single older margin; nothing set at all, the
    // screen's own.
    private static double EdgeMargin(double? own, Venue.VenueSettings? settings)
    {
        var margin = own ?? settings?.QrCodeOffset ?? 0;
        return margin > 0 ? margin : DefaultEdgeMargin;
    }

    /// <summary>What the screen needs, beside its own song clock, to tell the moments apart.</summary>
    /// <remarks>Someone at the mic, playing or paused, is a performance; an ad is not. Break music
    /// is between singers like any other gap, so it is not part of the state.</remarks>
    internal static SetScreenStateCommand BuildScreenState(IPlaybackService? playback) => new()
    {
        PerformanceUnderWay = playback?.CurrentPerformance is not null,
    };
}
