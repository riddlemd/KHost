using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc in Edit User: the group ticks are plain checkboxes, and a tick must ask before it
/// is thrown away, as a typed name does.</summary>
public class EditUserDialogEscapeTests : BunitContext
{
    private readonly IDialogService _dialogs;
    private readonly IUserGroupsService _groups = Substitute.For<IUserGroupsService>();
    private readonly KHostUserGroup _regulars = new() { Id = Guid.NewGuid(), Name = "Regulars" };
    private int _closed;

    public EditUserDialogEscapeTests()
    {
        _dialogs = this.AddKHostTestDefaults().Dialogs;

        _groups.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PaginatedResult<KHostUserGroup> { Items = [_regulars], TotalCount = 1 });
        Services.AddSingleton(_groups);
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
    }

    [Fact]
    public void Escape_WithNothingChanged_Closes()
    {
        var cut = Render();

        cut.Find("[data-kh-escape]").Click();

        _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Escape_AfterAGroupTick_Asks()
    {
        var cut = Render();
        cut.Find(".kh-user-edit-dialog__group input").Change(true);

        cut.Find("[data-kh-escape]").Click();

        _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(0, _closed);
    }

    private IRenderedComponent<EditUserDialog> Render()
        => Render<EditUserDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.User, new KHostUser { Id = Guid.NewGuid(), Name = "Ada" })
            .Add(p => p.OnClose, () => _closed++));
}
