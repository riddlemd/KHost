using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

public partial class EditUserGroupDialog
{
    private const string _rootClassName = "kh-user-group-edit-dialog";


    [Parameter] public KHostUserGroup? Group { get; set; }

    [Parameter] public EventCallback<KHostUserGroup> OnSave { get; set; }

    private EditUserGroupModel _model = new();

    // DialogHost keys every dialog by request id, so a fresh instance is created per open; this
    // runs exactly once with Group already bound.
    protected override void OnInitialized()
    {
        _model = Group is null
            ? new EditUserGroupModel()
            : new EditUserGroupModel
            {
                Id = Group.Id,
                Name = Group.Name,
                Description = Group.Description,
                ExcludeFromSingerQueue = Group.ExcludeFromSingerQueue
            };

        EditContext = new EditContext(_model);
    }

    protected override async Task SaveAsync()
    {
        var group = Group ?? new KHostUserGroup { Id = _model.Id, Name = _model.Name };
        group.Name = _model.Name;
        group.Description = _model.Description;
        group.ExcludeFromSingerQueue = _model.ExcludeFromSingerQueue;

        await OnSave.InvokeAsync(group);
    }

    public record DialogRequest : EditDialogRequest<KHostUserGroup>
    {
        public DialogRequest(KHostUserGroup? value, Func<KHostUserGroup?, Task> onSave, Action? onCancel, Action? onClose)
            : base(value, onSave, onCancel, onClose)
        {
        }
    }
}
