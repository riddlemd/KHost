using KHost.Abstractions.Interactions.Requests;
using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Interactions.Handlers;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Interactions.Handlers;

/// <summary>A plugin asking for one of its pages: shown, and answered when the dialog closes; a page that is not
/// there is answered at once.</summary>
public class ShowPluginPageDialogHandlerTests
{
    private static readonly Guid PluginId = Guid.Parse("5a3e0000-0000-4000-8000-00000000a9e1");
    private static readonly PluginPage Page = new("counter", "Sample counter", "/p/web", "index.html", null);

    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IPluginPageService _pages = Substitute.For<IPluginPageService>();

    private ShowPluginPageDialogHandler Handler() => new(_dialogs, _pages, NullLogger<ShowPluginPageDialogHandler>.Instance);

    private static ShowPluginPageRequest Request(string key = "counter") => new() { PluginId = PluginId, Key = key };

    [Fact]
    public async Task HandleAsync_AKnownPage_IsShownAndAnsweredWhenItCloses()
    {
        Action? onClose = null;
        _pages.Find(PluginId.ToString(), "counter").Returns(Page);
        _dialogs.ShowPluginPageAsync(PluginId.ToString(), Page, Arg.Do<Action?>(close => onClose = close)).Returns(Task.CompletedTask);

        var task = Handler().HandleAsync(Request());

        Assert.False(task.IsCompleted);
        onClose!.Invoke();
        await task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task HandleAsync_APageThatIsNotThere_IsShownNowhereAndAnsweredAtOnce()
    {
        await Handler().HandleAsync(Request("missing")).WaitAsync(TimeSpan.FromSeconds(2));

        await _dialogs.DidNotReceiveWithAnyArgs().ShowPluginPageAsync(default!, default!, default);
    }

    [Fact]
    public async Task HandleAsync_CanceledWhileShown_CompletesAsCanceled()
    {
        _pages.Find(PluginId.ToString(), "counter").Returns(Page);
        using var cts = new CancellationTokenSource();

        var task = Handler().HandleAsync(Request(), cts.Token);
        cts.Cancel();

        await Assert.ThrowsAsync<TaskCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task HandleAsync_NoConsoleOpen_CompletesRatherThanHanging()
    {
        _pages.Find(PluginId.ToString(), "counter").Returns(Page);
        var dialogs = new DialogService(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());

        await new ShowPluginPageDialogHandler(dialogs, _pages, NullLogger<ShowPluginPageDialogHandler>.Instance)
            .HandleAsync(Request()).WaitAsync(TimeSpan.FromSeconds(2));
    }
}
