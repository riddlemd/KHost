using Bunit;
using KHost.UserInterface.Components.Dialogs;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>"Close KHost?": three answers, and the safe one is where Enter and Esc land.</summary>
public class CloseKHostDialogTests : BunitContext
{
    private string? _answer;

    public CloseKHostDialogTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    private IRenderedComponent<CloseKHostDialog> Open(int singers = 3, int songs = 7) => Render<CloseKHostDialog>(p => p
        .Add(d => d.IsOpen, true)
        .Add(d => d.SingerCount, singers)
        .Add(d => d.SongCount, songs)
        .Add(d => d.OnCloseKHost, () => _answer = "close")
        .Add(d => d.OnRestart, () => _answer = "restart")
        .Add(d => d.OnCancel, () => _answer = "cancel"));

    [Fact]
    public void OffersCancelRestartAndClose_InThatOrder()
    {
        var buttons = Open().FindAll(".kh-dialog__footer button").Select(b => b.TextContent.Trim());

        Assert.Equal(["Cancel", "Restart", "Close"], buttons);
    }

    [Fact]
    public void Opening_FocusesCancel()
    {
        var focused = Open().FindAll("[autofocus]");

        Assert.Single(focused);
        Assert.Equal("Cancel", focused[0].TextContent.Trim());
    }

    [Theory]
    [InlineData(".kh-close-khost-dialog__close-btn", "close")]
    [InlineData(".kh-close-khost-dialog__restart-btn", "restart")]
    [InlineData(".kh-close-khost-dialog__cancel-btn", "cancel")]
    public void EachButton_GivesItsOwnAnswer(string button, string answer)
    {
        Open().Find(button).Click();

        Assert.Equal(answer, _answer);
    }

    [Fact]
    public void Escape_Cancels()
    {
        Open().Find("[data-kh-escape]").Click();

        Assert.Equal("cancel", _answer);
    }

    [Fact]
    public void SaysRestartDoesNotClearSingers()
    {
        var text = Open().Find(".kh-close-khost-dialog__choices").TextContent;

        Assert.Contains("Close clears the singers and their queued songs.", text);
        Assert.Contains("Restart doesn't clear singers", text);
    }

    [Fact]
    public void ShowsWhoIsWaiting()
        => Assert.Equal("3 singers are waiting, with 7 songs queued.", Open().Find(".kh-close-khost-dialog__queue").TextContent.Trim());

    [Theory]
    [InlineData(0, 0, "Nobody is waiting in the queue.")]
    [InlineData(1, 0, "1 singer is waiting, with no songs queued.")]
    [InlineData(1, 1, "1 singer is waiting, with 1 song queued.")]
    [InlineData(2, 5, "2 singers are waiting, with 5 songs queued.")]
    public void QueueLine_ReadsNaturally(int singers, int songs, string expected)
        => Assert.Equal(expected, CloseKHostDialog.QueueLine(singers, songs));
}
