using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Skip, left of Play next: the singer up next moves down the queue as the venue sets
/// (<see cref="Venue.VenueSettings.SkipSingerPlaces"/>), keeping their songs.</summary>
public class NowPlayingPanelSkipTests : BunitContext
{
    private const string SkipSelector = ".kh-now-playing__skip";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly INextSingerCardService _nextSingerCard = Substitute.For<INextSingerCardService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly FakeTimeProvider _clock = new();
    private readonly Venue _venue = new() { Name = "Venue" };

    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _bob = new() { Id = Guid.NewGuid(), Name = "Bob" };
    private readonly KHostUser _cy = new() { Id = Guid.NewGuid(), Name = "Cy" };
    private readonly KHostUser _dee = new() { Id = Guid.NewGuid(), Name = "Dee" };

    public NowPlayingPanelSkipTests()
    {
        this.AddKHostTestDefaults();

        // No song loaded: only then does the console offer the buttons between songs.
        _playback.CurrentPerformance.Returns((Performance?)null);
        _playback.CurrentMedia.Returns((Media?)null);
        _playback.State.Returns(PlaybackState.Stopped);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(_ => _venue);

        Services.AddSingleton(venues);
        Services.AddSingleton(_playback);
        Services.AddSingleton(_nextSingerCard);
        Services.AddSingleton(appSettings);
        Services.AddSingleton(_queue);
        Services.AddSingleton(_flash);
        Services.AddSingleton<TimeProvider>(_clock);
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(Substitute.For<IAdService>());
    }

    [Fact]
    public void Skip_SitsJustLeftOfPlayNext()
    {
        _queue.Users.Returns([_ann, _bob]);

        var panel = Render<NowPlayingPanel>();

        Assert.NotNull(panel.Find($"{SkipSelector} + .kh-now-playing__play-next"));
        Assert.NotNull(panel.Find(SkipSelector).QuerySelector(".bi-skip-forward"));
    }

    [Fact]
    public void VenueDefault_SkipMovesThemToTheEnd()
    {
        _queue.Users.Returns([_ann, _bob, _cy, _dee]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 3));
        _flash.Received(1).Show("Ann moved to the end of the queue. Bob is up next.", FlashType.Success);
    }

    [Theory]
    [InlineData(1, 1, "Ann moved down 1 place. Bob is up next.")]
    [InlineData(2, 2, "Ann moved down 2 places. Bob is up next.")]
    // Fewer singers behind than the venue's places: the end is as far as there is.
    [InlineData(5, 3, "Ann moved down 3 places. Bob is up next.")]
    public void VenueSetsPlaces_SkipMovesThemThatFarDown(int places, int expectedIndex, string expectedFlash)
    {
        _venue.Settings.SkipSingerPlaces = places;
        _queue.Users.Returns([_ann, _bob, _cy, _dee]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, expectedIndex));
        _flash.Received(1).Show(expectedFlash, FlashType.Success);
    }

    [Fact]
    public void Title_SaysWhoMovesAndHowFar()
    {
        _venue.Settings.SkipSingerPlaces = 2;
        _queue.Users.Returns([_ann, _bob, _cy]);

        var panel = Render<NowPlayingPanel>();

        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann: move them down 2 places", panel.Find(SkipSelector).GetAttribute("title")));
    }

    [Fact]
    public void Title_ToTheEnd()
    {
        _queue.Users.Returns([_ann, _bob]);

        var panel = Render<NowPlayingPanel>();

        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann: move them to the end of the queue", panel.Find(SkipSelector).GetAttribute("title")));
    }

    /// <summary>Another venue or host picked, or the venue saved: the title follows the new distance.</summary>
    [Fact]
    public async Task Title_FollowsAVenueChange()
    {
        _queue.Users.Returns([_ann, _bob, _cy]);
        var panel = Render<NowPlayingPanel>();
        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann: move them to the end of the queue", panel.Find(SkipSelector).GetAttribute("title")));

        _venue.Settings.SkipSingerPlaces = 2;
        await Services.GetRequiredService<KHost.Abstractions.Messaging.IMessageBroker>()
            .PublishAsync(new KHost.Abstractions.Messaging.Messages.SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann: move them down 2 places", panel.Find(SkipSelector).GetAttribute("title")), TimeSpan.FromSeconds(5));
    }

    /// <summary>The card stays up and follows the queue to whoever is next now (the card service hears
    /// the move); the panel neither takes it down nor puts it up again.</summary>
    [Fact]
    public void CardUp_SkipLeavesTheCardToFollowTheQueue()
    {
        _nextSingerCard.IsAnnounced.Returns(true);
        _queue.Users.Returns([_ann, _bob]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 1));
        _nextSingerCard.DidNotReceive().WithdrawAsync();
        _nextSingerCard.DidNotReceive().AnnounceAsync();
    }

    [Fact]
    public void CardDown_SkipLeavesTheScreenAlone()
    {
        _queue.Users.Returns([_ann, _bob]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 1));
        _nextSingerCard.DidNotReceive().WithdrawAsync();
        _nextSingerCard.DidNotReceive().AnnounceAsync();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void NobodyToSkipPast_SkipIsGreyedOut(int singers)
    {
        _queue.Users.Returns([.. new[] { _ann, _bob }.Take(singers)]);

        var button = Render<NowPlayingPanel>().Find(SkipSelector);

        Assert.True(button.HasAttribute("disabled"));
    }

    /// <summary>A double click skips one singer, not two: the second click would land on whoever
    /// had just come up.</summary>
    [Fact]
    public void DoubleClick_SkipsOnce()
    {
        _queue.Users.Returns([_ann, _bob, _cy]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();
        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(Arg.Any<Guid>(), Arg.Any<int>()));
        _queue.Users.Returns([_bob, _cy, _ann]);
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        panel.Find(SkipSelector).Click();

        _queue.Received(1).MoveUserToIndexAsync(Arg.Any<Guid>(), Arg.Any<int>());
    }

    [Fact]
    public void TwoDeliberatePresses_SkipTwoSingers()
    {
        _queue.Users.Returns([_ann, _bob, _cy]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();
        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 2));
        _queue.Users.Returns([_bob, _cy, _ann]);
        _clock.Advance(TimeSpan.FromSeconds(1));
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_bob.Id, 2));
    }
}
