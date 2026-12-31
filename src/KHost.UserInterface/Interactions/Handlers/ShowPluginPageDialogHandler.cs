using KHost.Abstractions.Interactions.Requests;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Interactions.Handlers;

/// <summary>Opens a plugin's page in a dialog and waits for it to close, so a plugin awaiting it knows when the host
/// is done with the page.</summary>
public class ShowPluginPageDialogHandler : IInteractionHandler<ShowPluginPageRequest>
{
    private readonly IDialogService _dialogService;
    private readonly IPluginPageService _pages;
    private readonly ILogger<ShowPluginPageDialogHandler> _logger;

    public ShowPluginPageDialogHandler(IDialogService dialogService, IPluginPageService pages, ILogger<ShowPluginPageDialogHandler> logger)
    {
        _dialogService = dialogService;
        _pages = pages;
        _logger = logger;
    }

    public Task HandleAsync(ShowPluginPageRequest request, CancellationToken cancellationToken = default)
    {
        var pluginId = request.PluginId.ToString();
        var page = _pages.Find(pluginId, request.Key);

        // Nothing to open: shown nowhere, answered at once, as a request with no console is.
        if (page is null)
        {
            _logger.LogWarning("Plugin {PluginId} asked to open page {PageKey}, which it does not have or is not loaded", pluginId, request.Key);
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        InteractionCompletion.LinkCancellation(tcs, cancellationToken);

        _ = _dialogService.ShowPluginPageAsync(pluginId, page, onClose: () => tcs.TrySetResult());

        return tcs.Task;
    }
}
