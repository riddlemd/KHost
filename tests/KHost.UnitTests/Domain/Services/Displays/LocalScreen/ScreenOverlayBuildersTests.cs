using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.IPC.SignalR.Contracts;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>What the screen is told about the whole picture: where everything goes, and the moment.</summary>
public class ScreenOverlayBuildersTests
{
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();

    private static ScreenLayout Layout(int topGap = 0, int bottomGap = 0, params ScreenLayoutItem[] items)
        => new() { Items = [.. items], TopGap = topGap, BottomGap = bottomGap };

    [Fact]
    public void BuildScreenLayout_ListsEveryComponentInOrder()
    {
        var command = ScreenOverlayBuilders.BuildScreenLayout(new Venue.VenueSettings(), Layout());

        Assert.Equal(ScreenLayouts.Items, command.Items.Select(i => i.Item));
        Assert.All(command.Items, item => Assert.Equal(ScreenSlot.Off, item.Slot));
    }

    [Fact]
    public void BuildScreenLayout_CarriesEachComponentsRowPlaceSizeAndMoments()
    {
        var command = ScreenOverlayBuilders.BuildScreenLayout(null, Layout(0, 0,
            new ScreenLayoutItem { Item = ScreenItem.SongTitle, Slot = ScreenSlot.Top, Order = 4, Size = ScreenItemSize.Large, Moments = ScreenMoments.Singing },
            new ScreenLayoutItem { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Order = 2, Size = ScreenItemSize.Small, Moments = ScreenMoments.Singing }));

        var singer = command.Items.Single(i => i.Item == ScreenItem.SingerName);
        var song = command.Items.Single(i => i.Item == ScreenItem.SongTitle);

        // Renumbered from 0 along the row, saved order kept.
        Assert.Equal((ScreenSlot.Top, 0, ScreenItemSize.Small, ScreenMoments.Singing), (singer.Slot, singer.Order, singer.Size, singer.Moments));
        Assert.Equal((ScreenSlot.Top, 1, ScreenItemSize.Large, ScreenMoments.Singing), (song.Slot, song.Order, song.Size, song.Moments));
    }

    /// <summary>Each row's gap rides along, held within its row.</summary>
    [Fact]
    public void BuildScreenLayout_CarriesEachRowsGap()
    {
        var command = ScreenOverlayBuilders.BuildScreenLayout(null, Layout(1, 9,
            new ScreenLayoutItem { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Moments = ScreenMoments.Singing },
            new ScreenLayoutItem { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Top, Order = 1, Moments = ScreenMoments.All },
            new ScreenLayoutItem { Item = ScreenItem.UpNext, Slot = ScreenSlot.Bottom, Moments = ScreenMoments.Singing }));

        Assert.Equal((1, 1), (command.TopGap, command.BottomGap));
    }

    /// <summary>The old QR offset is the margin both rows keep from the screen's edges.</summary>
    [Fact]
    public void BuildScreenLayout_ADraft_SaysSo()
    {
        Assert.True(ScreenOverlayBuilders.BuildScreenLayout(null, Layout(), draft: true).Draft);
        Assert.False(ScreenOverlayBuilders.BuildScreenLayout(null, Layout()).Draft);
    }

    [Fact]
    public void BuildScreenLayout_TheVenuesOffset_IsTheEdgeMargin()
    {
        var command = ScreenOverlayBuilders.BuildScreenLayout(new Venue.VenueSettings { QrCodeOffset = 1.5 }, Layout());

        Assert.Equal(1.5, command.EdgeMargin);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void BuildScreenLayout_NoOffsetSet_TakesTheScreensDefault(double offset)
    {
        var command = ScreenOverlayBuilders.BuildScreenLayout(new Venue.VenueSettings { QrCodeOffset = offset }, Layout());

        Assert.Equal(0.2, command.EdgeMargin);
    }

    [Fact]
    public void BuildScreenLayout_NoVenue_TakesTheScreensDefault()
    {
        Assert.Equal(0.2, ScreenOverlayBuilders.BuildScreenLayout(null, Layout()).EdgeMargin);
    }

    [Fact]
    public void BuildScreenState_SomeoneAtTheMicAndBreakMusicPlaying_SaysBoth()
    {
        _playback.CurrentPerformance.Returns(new Performance());
        _breakMusic.State.Returns(BreakMusicState.Playing);

        var state = ScreenOverlayBuilders.BuildScreenState(_playback, _breakMusic);

        Assert.Equal((true, true), (state.PerformanceUnderWay, state.BreakMusicPlaying));
    }

    /// <summary>Paused or suspended, the room hears something else; an ad is no performance.</summary>
    [Theory]
    [InlineData(BreakMusicState.Paused)]
    [InlineData(BreakMusicState.Suspended)]
    [InlineData(BreakMusicState.Stopped)]
    public void BuildScreenState_NothingUnderWay_SaysNeither(BreakMusicState breakMusic)
    {
        _playback.CurrentPerformance.Returns((Performance?)null);
        _playback.CurrentMedia.Returns(new Media { Title = "Two-for-one", FilePath = "/ad.mp4" });
        _breakMusic.State.Returns(breakMusic);

        var state = ScreenOverlayBuilders.BuildScreenState(_playback, _breakMusic);

        Assert.Equal((false, false), (state.PerformanceUnderWay, state.BreakMusicPlaying));
    }

    [Fact]
    public void BuildScreenState_NoServices_SaysNeither()
    {
        var state = ScreenOverlayBuilders.BuildScreenState(null, null);

        Assert.Equal((false, false), (state.PerformanceUnderWay, state.BreakMusicPlaying));
    }
}
