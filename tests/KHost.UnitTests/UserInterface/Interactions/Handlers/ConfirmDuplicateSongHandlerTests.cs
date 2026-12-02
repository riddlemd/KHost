using KHost.Abstractions.Interactions.Requests;
using KHost.UserInterface.Interactions.Handlers;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Interactions.Handlers;

public class ConfirmDuplicateSongHandlerTests
{
    private static ConfirmDuplicateSongRequest MakeRequest()
        => new("Song", 1, null);

    [Fact]
    public async Task HandleAsync_CancelledAfterRequestIsShown_CompletesAsCancelled()
    {
        var dialogService = Substitute.For<IDialogService>();
        var handler = new ConfirmDuplicateSongHandler(dialogService);
        using var cts = new CancellationTokenSource();

        var task = handler.HandleAsync(MakeRequest(), cts.Token);
        Assert.False(task.IsCompleted);

        cts.Cancel();

        await Assert.ThrowsAsync<TaskCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void HandleAsync_ATitleWithMarkup_ShowsItAsText()
    {
        var dialogService = Substitute.For<IDialogService>();
        var handler = new ConfirmDuplicateSongHandler(dialogService);

        _ = handler.HandleAsync(new ConfirmDuplicateSongRequest("Song <Live>", 1, null));

        dialogService.Received(1).ShowConfirmationAsync(
            Arg.Is<string>(message => message.StartsWith("<span class=\"kh-emphasis\">Song &lt;Live&gt;</span> is already")),
            Arg.Any<Func<Task>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task HandleAsync_NoConsoleOpen_CompletesRatherThanHanging()
    {
        var dialogService = new DialogService(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());
        var handler = new ConfirmDuplicateSongHandler(dialogService);

        var result = await handler.HandleAsync(MakeRequest(), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(result);
    }
}
