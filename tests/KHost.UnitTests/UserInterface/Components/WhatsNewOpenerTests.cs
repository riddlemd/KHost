using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>Opens "What's new" by itself once after an update, and only in a quiet room.</summary>
public class WhatsNewOpenerTests : BunitContext
{
    private readonly IWhatsNew _whatsNew = Substitute.For<IWhatsNew>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly WhatsNewRange _range = new("2.6.0", "2.7.0");

    public WhatsNewOpenerTests()
    {
        Services.AddSingleton(_whatsNew);
        Services.AddSingleton(_dialogs);
        Services.AddSingleton(_playback);
        Services.AddSingleton(_queue);
        _whatsNew.Pending.Returns(_range);
        _whatsNew.TryOffer().Returns(true, false);
        _playback.State.Returns(PlaybackState.Stopped);
        _queue.Users.Returns([]);
    }

    [Fact]
    public async Task AfterAnUpdate_InAQuietRoom_Opens()
    {
        Render<WhatsNewOpener>();

        await _dialogs.Received(1).ShowWhatsNewAsync(_range, Arg.Any<Action?>());
        _whatsNew.Received().IsShowing = true;
    }

    [Fact]
    public async Task NothingWaiting_DoesNotOpen()
    {
        _whatsNew.Pending.Returns((WhatsNewRange?)null);

        Render<WhatsNewOpener>();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowWhatsNewAsync(default!, default);
    }

    [Theory]
    [InlineData(PlaybackState.Playing)]
    [InlineData(PlaybackState.Paused)]
    public async Task ASongOnTheMainChannel_LeavesItToTheBanner(PlaybackState state)
    {
        _playback.State.Returns(state);

        Render<WhatsNewOpener>();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowWhatsNewAsync(default!, default);
        _whatsNew.DidNotReceive().TryOffer();
    }

    [Fact]
    public async Task SomebodyQueued_LeavesItToTheBanner()
    {
        _queue.Users.Returns([new KHostUser { Name = "Alex" }]);

        Render<WhatsNewOpener>();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowWhatsNewAsync(default!, default);
    }

    /// <summary>A second console (a reload, another page with the layout) doesn't open it again.</summary>
    [Fact]
    public async Task OpensOncePerRun()
    {
        Render<WhatsNewOpener>();
        Render<WhatsNewOpener>();

        await _dialogs.Received(1).ShowWhatsNewAsync(_range, Arg.Any<Action?>());
    }

    [Fact]
    public async Task ClosingIt_MarksItSeen()
    {
        Action? onClose = null;
        _dialogs.ShowWhatsNewAsync(_range, Arg.Do<Action?>(a => onClose = a)).Returns(Task.CompletedTask);

        Render<WhatsNewOpener>();
        onClose!.Invoke();

        _whatsNew.Received(1).MarkSeen();
        _whatsNew.Received().IsShowing = false;
    }
}
