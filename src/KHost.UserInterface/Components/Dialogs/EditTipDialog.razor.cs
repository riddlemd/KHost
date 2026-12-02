using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

public partial class EditTipDialog : IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IUsersService UsersService { get; set; } = default!;

    private const string _rootClassName = "kh-tip-edit-dialog";

    private const int SingerResultLimit = 20;

    [Parameter] public bool IsOpen { get; set; }
    [Parameter] public Tip? Tip { get; set; }
    [Parameter] public Guid? UserId { get; set; }

    /// <summary>False for a tip added from the console, where a date field has only one answer.</summary>
    [Parameter] public bool ShowDate { get; set; } = true;

    [Parameter] public EventCallback<Tip> OnSave { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }

    private ElementReference _amountRef;
    private IJSObjectReference? _currencyModule;
    private IJSObjectReference? _currencyHandle;

    private bool _isNew;
    private KHostUser? _singer;
    private EditTipModel _model = new();
    private EditContext _editContext = default!;
    // What was last written into the input, so a re-render never overwrites what is being typed.
    private int? _pushedCents;

    // DialogHost keys every dialog by request id, so a fresh instance is created per open; this
    // runs exactly once with Tip already bound.
    protected override async Task OnInitializedAsync()
    {
        _isNew = Tip is null;
        _model = Tip is null
            ? new EditTipModel()
            : new EditTipModel
            {
                Id = Tip.Id,
                // The singer-locked overload can hand over a blank tip, and Guid.Empty has to
                // read as "not chosen" for [Required] to fail on it.
                UserId = Tip.UserId == Guid.Empty ? null : Tip.UserId,
                VenueId = Tip.VenueId,
                AmountInCents = Tip.AmountInCents,
                // ToLocalTime reads an Unspecified kind as UTC, which is what SQLite hands back.
                CreatedDate = Tip.CreatedDate.ToLocalTime(),
                PaymentMethod = Tip.PaymentMethod,
                Notes = Tip.Notes
            };

        if (UserId.HasValue)
            _model.UserId = UserId.Value;

        _editContext = new EditContext(_model);
        _pushedCents = null;

        // A stored tip carries an id; the field shows a name.
        _singer = _model.UserId is null
            ? null
            : await UsersService.ReadAsync(_model.UserId.Value);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _currencyModule = await JS.InvokeAsync<IJSObjectReference>("import", "/js/currency-input.js");
            _currencyHandle = await _currencyModule.InvokeAsync<IJSObjectReference>("init", _amountRef);
        }

        // Not before the import is in: Blazor does not wait for one OnAfterRenderAsync before the
        // next, so the render the singer's read causes can arrive while the first is still
        // importing. That first pass pushes whatever the model holds once the module lands.
        if (_currencyHandle is null)
            return;

        // Only when the value actually changed underneath us. Pushing on every render put the
        // model's value back over whatever was half-typed, and the next change event reported that.
        if (_pushedCents != _model.AmountInCents)
        {
            _pushedCents = _model.AmountInCents;
            await _currencyModule!.InvokeVoidAsync("setValue", _amountRef, _model.AmountInCents);
        }
    }

    private async Task SubmitAsync()
    {
        if (_editContext.Validate())
            await SaveAsync();
    }

    private async Task SaveAsync()
    {
        // Validation has run, so the singer is set.
        var userId = _model.UserId!.Value;

        var tip = Tip ?? new Tip { Id = _model.Id, UserId = userId };
        tip.UserId = userId;
        tip.VenueId = _model.VenueId;
        tip.AmountInCents = _model.AmountInCents;
        // And ToUniversalTime reads Unspecified as local, which is what the picker hands back. The
        // two are not symmetric; they are each right for the direction they are used in.
        tip.CreatedDate = _model.CreatedDate.ToUniversalTime();
        tip.PaymentMethod = _model.PaymentMethod;
        tip.Notes = _model.Notes;

        // DialogHost closes after awaiting this itself; closing again here would also fire
        // OnClose's onCancel, marking a successful save as a cancel.
        try
        {
            await OnSave.InvokeAsync(tip);
        }
        catch (KHostException refused)
        {
            // A name or entry the store refuses: the host's to correct, here, with nothing else
            // they typed lost. DialogHost closes only after a save returns, so the dialog stays open.
            Flash.Show(refused.WhatHappened, FlashType.Warning);
        }
    }

    private async Task<IReadOnlyList<KHostUser>> SearchSingersAsync(string query)
    {
        var result = await UsersService.SearchAsync(query, 1, SingerResultLimit);

        return result.Items;
    }

    private Task OnSingerChangedAsync(KHostUser? singer)
    {
        _singer = singer;
        _model.UserId = singer?.Id;
        _editContext.NotifyFieldChanged(FieldIdentifier.Create(() => _model.UserId));

        return Task.CompletedTask;
    }

    private Task OnAmountChangedAsync(ChangeEventArgs e)
    {
        var digits = System.Text.RegularExpressions.Regex.Replace(e.Value?.ToString() ?? "", @"[^\d]", "");
        _model.AmountInCents = int.TryParse(digits, out var cents) ? cents : 0;
        // The input already shows what was typed; re-pushing it would fight the caret.
        _pushedCents = _model.AmountInCents;
        _editContext.NotifyFieldChanged(FieldIdentifier.Create(() => _model.AmountInCents));
        return Task.CompletedTask;
    }

    public async Task CloseAsync()
    {
        IsOpen = false;

        await OnClose.InvokeAsync();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        try
        {
            if (_currencyHandle is not null) await _currencyHandle.InvokeVoidAsync("dispose");
            if (_currencyHandle is not null) await _currencyHandle.DisposeAsync();
            if (_currencyModule is not null) await _currencyModule.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is gone, and the listeners and module with it.
        }
    }

    public record DialogRequest : EditDialogRequest<Tip>
    {
        public Guid? UserId { get; init; }

        public DialogRequest(Tip? value, Func<Tip?, Task> onSave, Action? onCancel, Action? onClose) : base(value, onSave, onCancel, onClose)
        {
        }

        public DialogRequest(Tip? value, Guid? lockedUserId, Func<Tip?, Task> onSave, Action? onCancel, Action? onClose, bool showDate = true)
            : base(value, onSave, onCancel, onClose)
        {
            UserId = lockedUserId;
            ShowDate = showDate;
        }

        public bool ShowDate { get; init; } = true;
    }
}
