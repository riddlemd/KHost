using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The selected singer's header buttons (songs, tip, edit) are plain icons at the singer
/// queue's row-button size, not filled primary buttons.</summary>
public class SelectedSingerInfoPanelHeaderButtonsTests : BunitContext
{
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly KHostUser _singer = new() { Id = Guid.NewGuid(), Name = "Ann" };

    public SelectedSingerInfoPanelHeaderButtonsTests()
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
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton(Substitute.For<IDialogService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
    }

    [Fact]
    public void MenuButtons_ArePlainIcons()
    {
        var cut = Render<SelectedSingerInfoPanel>();

        var buttons = cut.FindAll(".kh-selected-singer-info-panel__menu-btn");
        Assert.NotEmpty(buttons);
        Assert.All(buttons, b =>
        {
            Assert.Contains("kh-button--icon-minimal", b.ClassList);
            Assert.DoesNotContain("kh-button--primary", b.ClassList);
        });
    }
}
