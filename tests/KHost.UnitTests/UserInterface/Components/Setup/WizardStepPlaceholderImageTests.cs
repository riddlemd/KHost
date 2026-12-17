using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UnitTests.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Components.Setup;

namespace KHost.UnitTests.UserInterface.Components.Setup;

public class WizardStepPlaceholderImageTests : BunitContext
{
    private readonly Media _card = new() { FilePath = "/karaoke/Images/card.png", Title = "Card", Type = MediaType.Image, ImageScaling = ImageScaling.Stretch };
    private IMediaService _media = default!;
    private (Guid? MediaId, ImageScaling? Scaling)? _handedOn;

    public WizardStepPlaceholderImageTests()
    {
        this.AddKHostTestDefaults();

        _media = Services.AddNewVenuesSection(_card);
        _media.ReadAsync(_card.Id).Returns(_card);
    }

    [Fact]
    public void NothingHanded_PicksNone_AndShowsNoImage()
    {
        var cut = Render();

        Assert.Equal("", Picker(cut).GetAttribute("value"));
        Assert.Empty(cut.FindAll(".kh-placeholder-image__image"));
        Assert.Empty(cut.FindAll("#wizard-placeholder-scaling"));
    }

    [Fact]
    public void ThePicker_IsLabelled()
        => Assert.Contains(Render().FindAll(".kh-placeholder-image .kh-form-label"), l => l.TextContent.Trim() == "Placeholder image");

    [Fact]
    public void TheImageHanded_IsPicked_AndPreviewedFromTheHostsImageRoute()
    {
        var cut = Render(_card.Id);

        Assert.Equal("Card", Picker(cut).GetAttribute("value"));
        Assert.Equal($"/media/image/{_card.Id}", cut.Find(".kh-placeholder-image__image").GetAttribute("src"));
    }

    [Fact]
    public async Task Next_HandsOnThePickedImage()
    {
        var cut = Render();

        await cut.InvokeAsync(() => Picker(cut).Focus());
        await cut.InvokeAsync(() => cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == "Card").Click());
        await ClickNextAsync(cut);

        Assert.Equal((_card.Id, null), _handedOn);
    }

    [Fact]
    public void TheScalingHanded_IsChosen_AndThePreviewDrawsIt()
    {
        var cut = Render(_card.Id, ImageScaling.Fill);

        Assert.Equal(["Fill"], cut.FindAll("#wizard-placeholder-scaling option").Where(o => o.HasAttribute("selected")).Select(o => o.GetAttribute("value")));
        Assert.Contains("kh-placeholder-image__image--fill", cut.Find(".kh-placeholder-image__image").ClassList);
    }

    /// <summary>With no choice of its own the preview draws the picture as the library says it fills.</summary>
    [Fact]
    public void NoScalingChosen_PreviewsThePicturesOwn()
    {
        var cut = Render(_card.Id);

        Assert.Equal([""], cut.FindAll("#wizard-placeholder-scaling option").Where(o => o.HasAttribute("selected")).Select(o => o.GetAttribute("value")));
        Assert.Contains("kh-placeholder-image__image--stretch", cut.Find(".kh-placeholder-image__image").ClassList);
    }

    [Fact]
    public async Task Next_HandsOnThePickedScaling_WithTheImage()
    {
        var cut = Render(_card.Id);

        await cut.InvokeAsync(() => cut.Find("#wizard-placeholder-scaling").Change("Original"));
        Assert.Contains("kh-placeholder-image__image--original", cut.Find(".kh-placeholder-image__image").ClassList);
        await ClickNextAsync(cut);

        Assert.Equal((_card.Id, ImageScaling.Original), _handedOn);
    }

    /// <summary>The preview stands for a 1920-wide screen: a 960-wide picture at its own size covers half.</summary>
    [Fact]
    public async Task Original_DrawsThePictureAtItsShareOfTheScreen_OnceItsWidthIsKnown()
    {
        JSInterop.Setup<int>("Reflect.get", _ => true).SetResult(960);
        var cut = Render(_card.Id, ImageScaling.Original);
        Assert.Null(cut.Find(".kh-placeholder-image__image").GetAttribute("style"));

        await cut.Find(".kh-placeholder-image__image").TriggerEventAsync("onload", new Microsoft.AspNetCore.Components.Web.ProgressEventArgs());

        Assert.Equal("--kh-original-width: 50%", cut.Find(".kh-placeholder-image__image").GetAttribute("style"));
    }

    /// <summary>Only Original sizes the picture itself; every other choice fills the screen's box.</summary>
    [Fact]
    public async Task AnyOtherScaling_LeavesThePictureToTheBox()
    {
        JSInterop.Setup<int>("Reflect.get", _ => true).SetResult(960);
        var cut = Render(_card.Id, ImageScaling.Fill);

        await cut.Find(".kh-placeholder-image__image").TriggerEventAsync("onload", new Microsoft.AspNetCore.Components.Web.ProgressEventArgs());

        Assert.Null(cut.Find(".kh-placeholder-image__image").GetAttribute("style"));
    }

    /// <summary>A scaling kept with no image to scale would surprise the venue if it later gets one.</summary>
    [Fact]
    public async Task Next_WithTheImageCleared_HandsOnNoScalingEither()
    {
        var cut = Render(_card.Id, ImageScaling.Fill);

        await cut.InvokeAsync(() => Picker(cut).Input(""));
        await ClickNextAsync(cut);

        Assert.Equal((null, null), _handedOn);
    }

    /// <summary>The step is optional: moving on with nothing picked hands on none, a blank screen.</summary>
    [Fact]
    public async Task Next_WithNothingPicked_HandsOnNone()
    {
        var cut = Render();

        await ClickNextAsync(cut);

        Assert.Equal((null, null), _handedOn);
    }

    private IRenderedComponent<WizardStepPlaceholderImage> Render(Guid? mediaId = null, ImageScaling? scaling = null)
        => Render<WizardStepPlaceholderImage>(ps => ps
            .Add(p => p.MediaId, mediaId)
            .Add(p => p.Scaling, scaling)
            .Add(p => p.OnComplete, chosen => _handedOn = chosen));

    private static Task ClickNextAsync(IRenderedComponent<WizardStepPlaceholderImage> cut)
        => cut.InvokeAsync(() => cut.Find(".kh-setup-wizard__actions button").ClickAsync(new()));

    private static AngleSharp.Dom.IElement Picker(IRenderedComponent<WizardStepPlaceholderImage> cut)
        => cut.Find(".kh-media-picker .kh-combobox__input");
}
