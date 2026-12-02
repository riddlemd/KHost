using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

public partial class DialogHost : IDisposable
{
    [Inject] private IDialogService DialogService { get; set; } = default!;

    private readonly List<BaseDialogRequest> _stack = [];

    protected override void OnInitialized()
    {
        DialogService.ShowRequested += OnShowRequested;
    }

    private void OnShowRequested(object? sender, BaseDialogRequest request)
    {
        InvokeAsync(() =>
        {
            _stack.Add(request);
            StateHasChanged();
        });
    }

    private void Close(BaseDialogRequest request)
    {
        InvokeAsync(() =>
        {
            _stack.Remove(request);
            StateHasChanged();
        });
    }

    /// <summary>An edit dialog's Save: the caller's save first, then the dialog goes. A save the
    /// caller refuses by throwing leaves it open.</summary>
    private Func<T?, Task> SaveThenClose<T>(EditDialogRequest<T> request) where T : class
        => async value =>
        {
            if (request.OnSave is not null) await request.OnSave(value);
            Close(request);
        };

    /// <summary>Ends a dialog as its header's X would: the request hears it end, then it goes. A
    /// dialog that failed is ended the same way, so a caller awaiting its answer hears it.</summary>
    private void Dismiss(BaseDialogRequest request)
    {
        request.OnDismiss?.Invoke();
        Close(request);
    }

    public void Dispose()
    {
        DialogService.ShowRequested -= OnShowRequested;
    }
}
