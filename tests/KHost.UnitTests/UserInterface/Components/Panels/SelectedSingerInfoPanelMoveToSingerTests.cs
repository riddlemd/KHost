using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using KHost.Domain.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Each queued row's menu offers "Move to singer…": the host hands the song to another
/// singer in tonight's queue.</summary>
public class SelectedSingerInfoPanelMoveToSingerTests : BunitContext
{
    private const string MoveAction = ".kh-selected-singer-info-panel__move-singer-btn";

    private readonly IQueuedSongMover _mover = Substitute.For<IQueuedSongMover>();
    private readonly KHostUser _dana = new() { Id = Guid.NewGuid(), Name = "Dana" };
    private IFlashService _flash = default!;
    private Func<Guid, Task>? _pick;

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _mediaService = Substitute.For<IMediaService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();

    private readonly KHostUser _singer = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly Performance _first;
    private readonly Performance _second;

    private readonly Venue _venue = new()
    {
        Name = "Bar",
        Settings = new() { TippingEnabled = false, AllowAliases = true },
    };

    public SelectedSingerInfoPanelMoveToSingerTests()
    {
        _flash = this.AddKHostTestDefaults(dialogs: _dialogs, media: _mediaService).Flash;
        Services.AddSingleton(_mover);
        _dialogs.RequestMoveToSingerAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Do<Func<Guid, Task>>(p => _pick = p), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        _first = new Performance { Id = Guid.NewGuid(), SingerId = _singer.Id, MediaId = Guid.NewGuid(), Pitch = 1, SungAs = "flo" };
        _second = new Performance { Id = Guid.NewGuid(), SingerId = _singer.Id, MediaId = Guid.NewGuid() };

        _queue.SelectedUser.Returns(_singer);
        _queue.SelectedUserId.Returns(_singer.Id);
        _queue.Users.Returns(_ => [_singer, _dana]);
        _performances.ReadQueuedAsync().Returns(_ => [_first, _second]);

        _mediaService.ReadsMany(id => new Media
        {
            Id = id,
            FilePath = $"/music/{id}.mp4",
            Title = "Song",
            Status = MediaStatus.Ready,
        });

        // Tipping off: an unstubbed tips read is a null list the panel would sum.
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(_ => _venue);

        Services.AddSingleton(_queue);
        Services.AddSingleton(_performances);
        Services.AddSingleton(_playback);
        Services.AddSingleton(venues);
        Services.AddSingleton(Substitute.For<IMediaSearchService>());
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
    }

    [Fact]
    public void EveryQueuedRow_OffersMoveToSinger()
    {
        var actions = Render<SelectedSingerInfoPanel>().FindAll(MoveAction);

        Assert.Equal(2, actions.Count);
        Assert.All(actions, action =>
        {
            Assert.Contains("Move to singer", action.TextContent);
            Assert.False(action.HasAttribute("disabled"));
        });
    }

    [Fact]
    public void TheSongOnScreen_CannotBeMoved()
    {
        _playback.CurrentPerformance.Returns(_first);

        var actions = Render<SelectedSingerInfoPanel>().FindAll(MoveAction);

        Assert.True(actions[0].HasAttribute("disabled"));
        Assert.False(actions[1].HasAttribute("disabled"));
    }

    [Fact]
    public void WithNobodyElseInTheQueue_ThereIsNoOneToMoveItTo()
    {
        _queue.Users.Returns(_ => [_singer]);

        Assert.All(Render<SelectedSingerInfoPanel>().FindAll(MoveAction), a => Assert.True(a.HasAttribute("disabled")));
    }

    [Fact]
    public async Task PickingASinger_MovesTheSong_AndSaysWhere()
    {
        _mover.MoveToSingerAsync(_second.Id, _dana.Id).Returns(new EnqueueResult(EnqueueResultType.Queued, _second));
        Render<SelectedSingerInfoPanel>().FindAll(MoveAction)[1].Click();

        await _dialogs.Received(1).RequestMoveToSingerAsync("Song", _singer.Id, Arg.Any<Func<Guid, Task>>(), Arg.Any<Action?>());
        await _pick!(_dana.Id);

        await _mover.Received(1).MoveToSingerAsync(_second.Id, _dana.Id);
        _flash.Received(1).Show("Song moved to Dana's queue.", FlashType.Success);
    }

    [Fact]
    public async Task TheyAlreadyHaveIt_SaysSo()
    {
        _mover.MoveToSingerAsync(_second.Id, _dana.Id).Returns(new EnqueueResult(EnqueueResultType.AlreadyQueued));
        Render<SelectedSingerInfoPanel>().FindAll(MoveAction)[1].Click();

        await _pick!(_dana.Id);

        _flash.Received(1).Show("Dana already has Song queued.", FlashType.Warning);
    }

    [Fact]
    public async Task AnotherSingerHoldsIt_AndTheVenueRefusesThat_SaysWho()
    {
        var sam = new KHostUser { Id = Guid.NewGuid(), Name = "Sam" };
        _queue.Users.Returns(_ => [_singer, _dana, sam]);
        _mover.MoveToSingerAsync(_second.Id, _dana.Id).Returns(new EnqueueResult(EnqueueResultType.QueuedForAnotherSinger,
            Conflict: new Performance { SingerId = sam.Id, MediaId = _second.MediaId }));
        Render<SelectedSingerInfoPanel>().FindAll(MoveAction)[1].Click();

        await _pick!(_dana.Id);

        _flash.Received(1).Show("Sam already has Song queued, and this venue doesn't allow a song another singer has.", FlashType.Warning);
    }

    /// <summary>Declined at the duplicate warning: the host just said no, so nothing more is said.</summary>
    [Fact]
    public async Task DeclinedAtTheWarning_SaysNothing()
    {
        _mover.MoveToSingerAsync(_second.Id, _dana.Id).Returns(new EnqueueResult(EnqueueResultType.DeclinedAtWarning));
        Render<SelectedSingerInfoPanel>().FindAll(MoveAction)[1].Click();

        await _pick!(_dana.Id);

        _flash.DidNotReceive().Show(Arg.Any<string>(), Arg.Any<FlashType>());
    }
}
