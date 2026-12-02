using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.UserInterface.Components.Dialogs;
using KHost.Abstractions.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A save the store refuses (a group name already in use) is the host's to correct: the
/// dialog says why and keeps what was typed, as the singer and venue dialogs do.</summary>
public class EditUserGroupDialogRefusedSaveTests : BunitContext
{
    private readonly IFlashService _flash = Substitute.For<IFlashService>();

    public EditUserGroupDialogRefusedSaveTests()
    {
        this.AddKHostTestDefaults(flash: _flash);
    }

    [Fact]
    public async Task ASaveTheStoreRefuses_IsSaidInAFlash_AndTheDialogKeepsTheName()
    {
        var cut = Render<EditUserGroupDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.Group, new KHostUserGroup { Id = Guid.NewGuid(), Name = "Regulars" })
            .Add(d => d.OnSave, EventCallback.Factory.Create<KHostUserGroup>(this, (KHostUserGroup _) =>
                Task.FromException(new KHostException("That group name is already in use.", "Pick another name.", "KH-GROUP-NAME-TAKEN")))));

        cut.Find("input.kh-form-control").Change("Friday crew");
        await cut.Find(".kh-user-group-edit-dialog__save-btn").ClickAsync(new());

        _flash.Received(1).Show("That group name is already in use.", FlashType.Warning);
        Assert.Equal("Friday crew", cut.Find("input.kh-form-control").GetAttribute("value"));
    }
}
