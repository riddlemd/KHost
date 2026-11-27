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
            BreakMusicCardText = colours.BreakMusicCardText,
            BreakMusicCardBackground = colours.BreakMusicCardBackground,
            QrCodeFrame = colours.QrCodeFrame,
            QrCodeCaption = colours.QrCodeCaption,
        };
    }

    /// <summary>The layout as the screen places it: every component listed with its row and place in
    /// it, each row's gap, and the rows' inset from the edges.</summary>
    /// <remarks>The inset is the venue's old QR offset setting (percent of the shorter side), which
    /// now means the edge margin of both rows; unset is the screen's default.</remarks>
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
            EdgeMargin = settings is { QrCodeOffset: > 0 } ? settings.QrCodeOffset : DefaultEdgeMargin,
            Draft = draft,
        };
    }

    /// <summary>What the screen needs, beside its own song clock, to tell the moments apart.</summary>
    /// <remarks>Someone at the mic, playing or paused, is a performance; an ad is not. Break music
    /// counts only while it plays: paused or suspended, the room hears something else.</remarks>
    internal static SetScreenStateCommand BuildScreenState(IPlaybackService? playback, IBreakMusicService? breakMusic) => new()
    {
        PerformanceUnderWay = playback?.CurrentPerformance is not null,
        BreakMusicPlaying = breakMusic?.State == BreakMusicState.Playing,
    };
}
