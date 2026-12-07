using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc in Edit Media: the scaling select and the Swap and Mark-as-broken buttons write the
/// model without the form hearing, and must ask like a typed title does.</summary>
public class EditMediaDialogEscapeTests : BunitContext
{
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IMediaSearchService _search = Substitute.For<IMediaSearchService>();
    private int _closed;

    public EditMediaDialogEscapeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _search.Providers.Returns([]);
        Services.AddSingleton(_search);
        Services.AddSingleton(Substitute.For<IFileRevealService>());
        Services.AddSingleton(_dialogs);
    }

    [Fact]
    public void Escape_WithNothingChanged_Closes()
    {
        var cut = Render(Image());

        cut.Find("[data-kh-escape]").Click();

        _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Escape_AfterTheTitleChangeReachedDotNet_Asks()
    {
        var cut = Render(Image());
        cut.FindAll("input.kh-form-control")[0].Change("New title");

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterTheScalingSelect_Asks()
    {
        var cut = Render(Image());
        cut.Find("#edit-media-scaling").Change(nameof(ImageScaling.Stretch));

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterSwapTitleAndArtist_Asks()
    {
        var cut = Render(Image());
        cut.Find(".kh-media-edit-dialog__swap-btn").Click();

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterMarkAsBroken_Asks()
    {
        var cut = Render(Image());
        cut.Find(".kh-media-edit-dialog__status-btn").Click();

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    private static Media Image() => new()
    {
        Title = "Card", Artist = "Venue", FilePath = "/x.png", Format = "png", Type = MediaType.Image, Status = MediaStatus.Ready,
    };

    private void AssertAsked()
    {
        _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(0, _closed);
    }

    private IRenderedComponent<EditMediaDialog> Render(Media media)
        => Render<EditMediaDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Media, media).Add(p => p.OnClose, () => _closed++));
}
