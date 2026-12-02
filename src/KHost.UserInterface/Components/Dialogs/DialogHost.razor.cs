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

    /// <summary>Ends a dialog that failed as its header's X would, so a caller awaiting its answer
    /// hears it end.</summary>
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
