using KHost.Abstractions.Exceptions;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UserInterface.Components;

/// <summary>Shows a dialog instead of swapping the page, which would lose the queue mid-show.</summary>
public sealed class KHostErrorBoundary : ErrorBoundary, IDisposable
{
    /// <summary>A failure this soon after the page was drawn again is the page failing as it opens,
    /// not something new. The error dialog covers the page meanwhile, so the host cannot cause one.</summary>
    private static readonly TimeSpan _repeatWindow = TimeSpan.FromSeconds(5);

    private DateTimeOffset? _recoveredAt;

    [Inject] private IDialogService? DialogService { get; set; }
    [Inject] private ILogger<KHostErrorBoundary>? Logger { get; set; }
    [Inject] private NavigationManager? Navigation { get; set; }

    // The clock is looked up, not injected: a fixture with none still renders the boundary.
    [Inject] private IServiceProvider? Services { get; set; }

    /// <summary>Raised once the failure is shown, for a holder that ends what failed rather than
    /// drawing it again: DialogHost closes the dialog.</summary>
    [Parameter] public EventCallback OnFailed { get; set; }

    private TimeProvider Clock => Services?.GetService<TimeProvider>() ?? TimeProvider.System;

    public void Dispose()
    {
        if (Navigation is not null)
            Navigation.LocationChanged -= OnLocationChanged;
    }

    protected override void OnInitialized()
    {
        if (Navigation is not null)
            Navigation.LocationChanged += OnLocationChanged;
    }

    protected override async Task OnErrorAsync(Exception exception)
    {
        // A KHostException was thrown by someone who knew what it meant; anything else is a bug,
        // and the host still has to be told something they can act on and quote.
        var presentable = exception as KHostException ?? Unexpected(exception);

        // The base class logs; this one does not call it, so the detail would otherwise be lost.
        Logger?.LogError(exception, "Error boundary caught {ExceptionType}", exception.GetType().Name);

        // The page failed again as it was drawn again: another recovery would only fail once more,
        // without end. The dialog already said why; the error content stays until the host leaves.
        if (!OnFailed.HasDelegate && _recoveredAt is { } recovered && Clock.GetUtcNow() - recovered < _repeatWindow)
        {
            _recoveredAt = null;
            Logger?.LogWarning("The page failed again as it reopened; showing the error in its place");
            return;
        }

        await DialogService!.ShowErrorAsync(presentable);

        if (OnFailed.HasDelegate)
        {
            await OnFailed.InvokeAsync();
            return;
        }

        // Without this the boundary stays tripped and swaps the whole page for its error content,
        // which is the wrong outcome when the failure has already been explained in a dialog.
        // Yielded first: the base marks the boundary tripped only after this method returns, so a
        // Recover before then finds nothing to undo and the page stays swapped out.
        await Task.Yield();
        _recoveredAt = Clock.GetUtcNow();
        Recover();
    }

    /// <summary>Another page is drawn fresh, so one that gave up does not hold the host on its error.</summary>
    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        _recoveredAt = null;
        InvokeAsync(Recover).LogFailures(Logger ?? (ILogger)NullLogger.Instance);
    }

    private static KHostException Unexpected(Exception exception)
        => new("KHost hit a problem it did not expect and stopped what it was doing.",
               "Whatever was running keeps running. If this repeats, the log has the detail.",
               $"KH-UNEXPECTED-{exception.GetType().Name}",
               exception);
}
