using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A singer name another singer has is said under the Name box before anything is saved.
/// Singer names ignore case and accents (the store's rule), so the check asks the same lookup the
/// store uses.</summary>
public class EditUserDialogNameTakenTests : BunitContext
{
    private readonly IUsersService _users = Substitute.For<IUsersService>();
    private readonly KHostUser _ada = new() { Id = Guid.NewGuid(), Name = "Ada" };
    private readonly List<KHostUser> _saves = [];

    public EditUserDialogNameTakenTests()
    {
        this.AddKHostTestDefaults(users: _users);
        var groups = Substitute.For<IUserGroupsService>();
        groups.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<KHostUserGroup>());
        Services.AddSingleton(groups);
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
    }

    [Fact]
    public async Task ANameAnotherSingerHas_IsSaidUnderTheName_AndNothingIsSaved()
    {
        _users.FindByNameAsync("mike").Returns(new KHostUser { Id = Guid.NewGuid(), Name = "Mike" });
        var cut = Render();

        cut.Find("input.kh-form-control").Change("mike");
        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Empty(_saves);
        Assert.Contains("There is already a singer called “mike”.", cut.Find(".validation-message").TextContent);
    }

    /// <summary>The lookup finds the singer being edited (their own name, re-cased): theirs to keep.</summary>
    [Fact]
    public async Task TheirOwnName_Saves()
    {
        _users.FindByNameAsync("ADA").Returns(_ada);
        var cut = Render();

        cut.Find("input.kh-form-control").Change("ADA");
        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Single(_saves);
    }

    [Fact]
    public async Task ChangingTheName_ClearsTheMessage_AndSaveTriesAgain()
    {
        _users.FindByNameAsync("Mike").Returns(new KHostUser { Id = Guid.NewGuid(), Name = "Mike" });
        var cut = Render();
        cut.Find("input.kh-form-control").Change("Mike");
        await cut.Find(SaveButton).ClickAsync(new());

        cut.Find("input.kh-form-control").Change("Mikey");
        Assert.Empty(cut.FindAll(".validation-message"));
        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Equal("Mikey", Assert.Single(_saves).Name);
    }

    private const string SaveButton = ".kh-user-edit-dialog__save-btn";

    private IRenderedComponent<EditUserDialog> Render()
        => Render<EditUserDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.User, _ada)
            .Add(d => d.OnSave, EventCallback.Factory.Create<KHostUser>(this, (KHostUser u) => _saves.Add(u))));
}
