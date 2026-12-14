using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A group name another group has is said under the Name box before anything is saved, as
/// "Name is required" is. Group names are unique exactly as typed (the store's rule), so a name
/// differing only in case is a different group.</summary>
public class EditUserGroupDialogNameTakenTests : BunitContext
{
    private readonly IUserGroupsService _groups = Substitute.For<IUserGroupsService>();
    private readonly KHostUserGroup _staff = new() { Id = Guid.NewGuid(), Name = "Staff" };
    private readonly KHostUserGroup _fridayCrew = new() { Id = Guid.NewGuid(), Name = "Friday crew" };
    private readonly List<KHostUserGroup> _saves = [];

    public EditUserGroupDialogNameTakenTests()
    {
        this.AddKHostTestDefaults();
        _groups.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PaginatedResult<KHostUserGroup> { Items = [_staff, _fridayCrew], TotalCount = 2 });
        Services.AddSingleton(_groups);
    }

    [Fact]
    public async Task ANameAnotherGroupHas_IsSaidUnderTheName_AndNothingIsSaved()
    {
        var cut = Render();

        cut.Find("input.kh-form-control").Change("Friday crew");
        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Empty(_saves);
        Assert.Contains("There is already a group called “Friday crew”.", cut.Find(".validation-message").TextContent);
    }

    [Fact]
    public async Task ItsOwnName_Saves()
    {
        var cut = Render();

        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Single(_saves);
    }

    [Fact]
    public async Task ANameDifferingOnlyInCase_Saves()
    {
        var cut = Render();

        cut.Find("input.kh-form-control").Change("friday crew");
        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Single(_saves);
    }

    [Fact]
    public async Task ChangingTheName_ClearsTheMessage_AndSaveTriesAgain()
    {
        var cut = Render();
        cut.Find("input.kh-form-control").Change("Friday crew");
        await cut.Find(SaveButton).ClickAsync(new());

        cut.Find("input.kh-form-control").Change("Saturday crew");
        Assert.Empty(cut.FindAll(".validation-message"));
        await cut.Find(SaveButton).ClickAsync(new());

        Assert.Equal("Saturday crew", Assert.Single(_saves).Name);
    }

    private const string SaveButton = ".kh-user-group-edit-dialog__save-btn";

    private IRenderedComponent<EditUserGroupDialog> Render()
        => Render<EditUserGroupDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.Group, _staff)
            .Add(d => d.OnSave, EventCallback.Factory.Create<KHostUserGroup>(this, (KHostUserGroup g) => _saves.Add(g))));
}
