using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Skip, left of Play next: the singer up next moves by the venue's step for how many times
/// they have been skipped since they last sang (<see cref="Venue.VenueSettings.SkipSteps"/>,
/// through a real <see cref="SingerSkips"/>), keeping their songs.</summary>
public class NowPlayingPanelSkipTests : BunitContext
{
    private const string SkipSelector = ".kh-now-playing__skip";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly INextSingerCardService _nextSingerCard = Substitute.For<INextSingerCardService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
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

        // Nobody has sung tonight unless a test says so.
        _performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>())
            .Returns(new Dictionary<Guid, int>());

        Services.AddSingleton(venues);
        Services.AddSingleton(_playback);
        Services.AddSingleton(_nextSingerCard);
        Services.AddSingleton(appSettings);
        Services.AddSingleton(_queue);
        Services.AddSingleton(_flash);
        Services.AddSingleton<TimeProvider>(_clock);
        Services.AddSingleton(_performances);
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(Substitute.For<IAdService>());
        Services.AddSingleton<ISingerSkips>(sp => new SingerSkips(sp.GetRequiredService<IMessageBroker>(), _queue, venues,
            _performances, sp.GetRequiredService<IShowNightClock>(), sp, NullLogger<SingerSkips>.Instance));
    }

    [Fact]
    public void Skip_SitsJustLeftOfPlayNext()
    {
        _queue.Users.Returns([_ann, _bob]);

        var panel = Render<NowPlayingPanel>();

        Assert.NotNull(panel.Find($"{SkipSelector} + .kh-now-playing__play-next"));
        Assert.NotNull(panel.Find(SkipSelector).QuerySelector(".bi-skip-forward"));
    }

    /// <summary>The default steps: a first skip moves them down one place.</summary>
    [Fact]
    public void VenueDefault_FirstSkipMovesThemDownOne()
    {
        _queue.Users.Returns([_ann, _bob, _cy, _dee]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 1));
        _flash.Received(1).Show("Ann moved down 1 place (1st skip). Bob is up next.", FlashType.Success);
    }

    [Theory]
    [InlineData(1, 1, "Ann moved down 1 place (1st skip). Bob is up next.")]
    [InlineData(2, 2, "Ann moved down 2 places (1st skip). Bob is up next.")]
    // Fewer singers behind than the step's places: the end is as far as there is.
    [InlineData(5, 3, "Ann moved down 3 places (1st skip). Bob is up next.")]
    public void StepOfPlaces_SkipMovesThemThatFarDown(int places, int expectedIndex, string expectedFlash)
    {
        _venue.Settings.SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.Places, Places = places }] };
        _queue.Users.Returns([_ann, _bob, _cy, _dee]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, expectedIndex));
        _flash.Received(1).Show(expectedFlash, FlashType.Success);
    }

    [Fact]
    public void StepToTheEnd_SaysSo()
    {
        _venue.Settings.SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.ToEnd }] };
        _queue.Users.Returns([_ann, _bob, _cy, _dee]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 3));
        _flash.Received(1).Show("Ann moved to the end (1st skip). Bob is up next.", FlashType.Success);
    }

    [Fact]
    public void StepRemove_TakesThemOutOfTheQueue()
    {
        _venue.Settings.SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.Remove }] };
        _queue.Users.Returns([_ann, _bob, _cy]);

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).RemoveUserAsync(_ann.Id));
        _queue.DidNotReceive().MoveUserToIndexAsync(Arg.Any<Guid>(), Arg.Any<int>());
        _flash.Received(1).Show("Ann taken out of the queue (1st skip). Bob is up next.", FlashType.Success);
    }

    [Fact]
    public void Title_SaysWhoAndTheStepTheirSkipWouldTake()
    {
        _venue.Settings.SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.Places, Places = 2 }] };
        _queue.Users.Returns([_ann, _bob, _cy]);

        var panel = Render<NowPlayingPanel>();

        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann (1st skip): down 2 places", panel.Find(SkipSelector).GetAttribute("title")));
    }

    /// <summary>Another venue or host picked, or the venue saved: the title follows the new steps.</summary>
    [Fact]
    public async Task Title_FollowsAVenueChange()
    {
        _queue.Users.Returns([_ann, _bob, _cy]);
        var panel = Render<NowPlayingPanel>();
        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann (1st skip): down 1 place", panel.Find(SkipSelector).GetAttribute("title")));

        _venue.Settings.SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.ToEnd }] };
        await Services.GetRequiredService<IMessageBroker>()
            .PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        panel.WaitForAssertion(() =>
            Assert.Equal("Skip Ann (1st skip): to the end", panel.Find(SkipSelector).GetAttribute("title")), TimeSpan.FromSeconds(5));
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
    public void NobodyToSkipPast_SkipIsGrayedOut(int singers)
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
        _queue.Users.Returns([_bob, _ann, _cy]);
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        panel.Find(SkipSelector).Click();

        _queue.Received(1).MoveUserToIndexAsync(Arg.Any<Guid>(), Arg.Any<int>());
    }

    /// <summary>Ann skipped twice without singing: her second skip takes the second step.</summary>
    [Fact]
    public void SameSingerSkippedAgain_TakesTheNextStep()
    {
        _queue.Users.Returns([_ann, _bob, _cy, _dee]);
        // Bob has sung tonight; Cy hasn't.
        _performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>())
            .Returns(new Dictionary<Guid, int> { [_bob.Id] = 1 });

        var panel = Render<NowPlayingPanel>();
        panel.Find(SkipSelector).Click();
        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 1));

        // The host puts Ann back on top and skips her again.
        _clock.Advance(TimeSpan.FromSeconds(1));
        panel.Find(SkipSelector).Click();

        panel.WaitForAssertion(() => _queue.Received(1).MoveUserToIndexAsync(_ann.Id, 2));
        _flash.Received(1).Show("Ann moved behind Cy (2nd skip). Bob is up next.", FlashType.Success);
    }
}
