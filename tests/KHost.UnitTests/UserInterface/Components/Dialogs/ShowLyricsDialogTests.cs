using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Looks a song's words up online while it is open.</summary>
public class ShowLyricsDialogTests : BunitContext
{
    private readonly ILyricsService _lyrics = Substitute.For<ILyricsService>();

    public ShowLyricsDialogTests()
    {
        this.AddKHostTestDefaults();
        Services.AddSingleton(_lyrics);
    }

    [Fact]
    public async Task Closing_StopsALookupStillUnderWay()
    {
        var token = CancellationToken.None;
        _lyrics.SearchAsync("Duet", Arg.Do<CancellationToken>(t => token = t))
            .Returns(new TaskCompletionSource<Lyrics?>().Task);
        Render<ShowLyricsDialog>(ps => ps.Add(d => d.IsOpen, true).Add(d => d.Query, "Duet"));

        await DisposeComponentsAsync();

        Assert.True(token.IsCancellationRequested);
    }
}
