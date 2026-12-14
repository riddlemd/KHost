using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

public partial class DialogHost : IDisposable
{
    [Inject] private IDialogService DialogService { get; set; } = default!;

    private readonly List<BaseDialogRequest> _stack = [];

    // Requests whose answer is being carried out, or was: by reference, since a request is a record.
    private readonly HashSet<object> _answering = new(ReferenceEqualityComparer.Instance);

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
            _answering.Remove(request);
            StateHasChanged();
        });
    }

    /// <summary>An edit dialog's Save: the caller's save first, then the dialog goes. A save the
    /// caller refuses by throwing leaves it open.</summary>
    private Func<T?, Task> SaveThenClose<T>(EditDialogRequest<T> request) where T : class
        => value => AnswerAsync(request, () => request.OnSave?.Invoke(value) ?? Task.CompletedTask);

    /// <summary>A dialog's answer (confirm, save, pick, submit): handed to the caller once, then the
    /// dialog goes.</summary>
    /// <remarks>A second press landing while the first answer is still being carried out is that same
    /// answer, not another: a double-clicked Remove removes once, a double-clicked Save adds one tip.
    /// An answer the caller refuses by throwing can be given again.</remarks>
    private async Task AnswerAsync(BaseDialogRequest request, Func<Task> answer)
    {
        if (!_answering.Add(request))
            return;

        try
        {
            await answer();
        }
        catch
        {
            _answering.Remove(request);
            throw;
        }

        Close(request);
    }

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
