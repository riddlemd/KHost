using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

public partial class EditUserGroupDialog
{
    private const string _rootClassName = "kh-user-group-edit-dialog";

    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IUserGroupsService Groups { get; set; } = default!;

    [Parameter] public KHostUserGroup? Group { get; set; }

    [Parameter] public EventCallback<KHostUserGroup> OnSave { get; set; }

    private EditUserGroupModel _model = new();
    private NameTakenMessage _nameTaken = default!;

    // pageSize 0 falls back to the repository's 50 and would miss groups past it.
    private const int AllGroups = 1000;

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
        _nameTaken = new NameTakenMessage(EditContext, () => _model.Name);
    }

    protected override async Task SaveAsync()
    {
        if (_nameTaken.Show(await NameTakenAsync()))
            return;

        var group = Group ?? new KHostUserGroup { Id = _model.Id, Name = _model.Name };
        group.Name = _model.Name;
        group.Description = _model.Description;
        group.ExcludeFromSingerQueue = _model.ExcludeFromSingerQueue;

        // DialogHost closes after awaiting this itself; closing again here would also fire
        // OnClose's onCancel, marking a successful save as a cancel.
        try
        {
            await OnSave.InvokeAsync(group);
        }
        catch (KHostException refused)
        {
            // A name or entry the store refuses: the host's to correct, here, with nothing else
            // they typed lost. DialogHost closes only after a save returns, so the dialog stays open.
            Flash.Show(refused.WhatHappened, FlashType.Warning);
        }
    }

    /// <summary>Another group's name, exactly as typed (the store's rule: names differing only in case
    /// are different groups); null when free.</summary>
    private async Task<string?> NameTakenAsync()
    {
        var groups = await Groups.ReadAllAsync(1, AllGroups);
        return groups.Items.Any(g => g.Id != _model.Id && g.Name == _model.Name)
            ? $"There is already a group called “{_model.Name}”."
            : null;
    }

    public record DialogRequest : EditDialogRequest<KHostUserGroup>
    {
        public DialogRequest(KHostUserGroup? value, Func<KHostUserGroup?, Task> onSave, Action? onCancel, Action? onClose)
            : base(value, onSave, onCancel, onClose)
        {
        }
    }
}
