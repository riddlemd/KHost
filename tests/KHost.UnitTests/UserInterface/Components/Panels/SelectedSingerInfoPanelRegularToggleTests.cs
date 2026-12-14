using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The Regular heart in the selected singer's header: a double-click toggles once. Both
/// clicks reading the same membership and each acting on it ran the change twice; two adds racing
/// can trip the membership's key and throw out of the click.</summary>
public class SelectedSingerInfoPanelRegularToggleTests : BunitContext
{
    private const string Heart = ".kh-selected-singer-info-panel__toggle-regular-btn";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IUserGroupsService _groups = Substitute.For<IUserGroupsService>();
    private readonly KHostUser _singer = new() { Id = Guid.NewGuid(), Name = "Ann" };

    public SelectedSingerInfoPanelRegularToggleTests()
    {
        this.AddKHostTestDefaults();
        _queue.SelectedUser.Returns(_singer);
        _queue.SelectedUserId.Returns(_singer.Id);

        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns(_ => []);
        Services.AddSingleton(_queue);
        Services.AddSingleton(performances);
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(Substitute.For<IMediaService>());
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton(Substitute.For<IMediaSearchService>());
        Services.AddSingleton(_groups);
        Services.AddSingleton(Substitute.For<IDialogService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DoubleClick_TogglesOnce(bool isRegular)
    {
        var hold = new TaskCompletionSource<bool>();
        _groups.IsUserInGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId).Returns(_ => hold.Task);
        var heart = Render<SelectedSingerInfoPanel>().Find(Heart);

        var first = heart.ClickAsync(new());
        var second = heart.ClickAsync(new());
        hold.SetResult(isRegular);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        await _groups.Received(isRegular ? 0 : 1).AddUserToGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId);
        await _groups.Received(isRegular ? 1 : 0).RemoveUserFromGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId);
    }

    /// <summary>The guard lasts only while a toggle runs: the next click after it finishes works.</summary>
    [Fact]
    public async Task ClickAgain_AfterTheFirstFinished_TogglesAgain()
    {
        _groups.IsUserInGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId).Returns(false, true);
        var cut = Render<SelectedSingerInfoPanel>();

        await cut.Find(Heart).ClickAsync(new());
        await cut.Find(Heart).ClickAsync(new());

        await _groups.Received(1).AddUserToGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId);
        await _groups.Received(1).RemoveUserFromGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId);
    }

    /// <summary>A failed change does not leave the heart dead for the rest of the night.</summary>
    [Fact]
    public async Task ClickAgain_AfterAFailedToggle_TogglesAgain()
    {
        _groups.IsUserInGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId)
            .Returns(Task.FromException<bool>(new InvalidOperationException("database is locked")), Task.FromResult(false));
        var cut = Render<SelectedSingerInfoPanel>();

        // Whether the failure escapes the click is not this test's question, only what comes after.
        await Record.ExceptionAsync(() => cut.Find(Heart).ClickAsync(new()));
        await cut.Find(Heart).ClickAsync(new());

        await _groups.Received(1).AddUserToGroupAsync(_singer.Id, KHostUserGroup.RegularGroupId);
    }
}
