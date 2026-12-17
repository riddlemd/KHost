using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Services;
using KHost.UnitTests.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Components.Pages;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages;

public class SetupPageTests : BunitContext
{
    private readonly IVenuesService _venuesService = Substitute.For<IVenuesService>();
    private readonly IAppSettingsService _appSettings = Substitute.For<IAppSettingsService>();
    private readonly IVisualiserPresetService _presets = Substitute.For<IVisualiserPresetService>();
    private readonly Media _card = new() { FilePath = "/karaoke/Images/card.png", Title = "Card", Type = MediaType.Image };

    public SetupPageTests()
    {
        this.AddKHostTestDefaults();

        Services.AddSingleton(_venuesService);
        Services.AddSingleton(_appSettings);
        Services.AddSingleton(_presets);
        Services.AddNewVenuesSection(_card);
        _presets.ReadAll().Returns([]);

        _venuesService.HasAnyAsync().Returns(false);
        _venuesService.CreateAsync(Arg.Any<Venue>()).Returns(c => c.Arg<Venue>());
        _appSettings.Current.Returns(new AppSettings());
    }

    [Fact]
    public void ANewMachine_StartsAtBackgrounds()
    {
        var cut = Render<SetupPage>();

        // Five steps: Backgrounds, Placeholder, Venue, FFmpeg, Media.
        Assert.Contains("Step 1 of 5", cut.Markup);
        Assert.NotEmpty(cut.FindAll(".kh-wizard-backgrounds"));
    }

    /// <summary>Backgrounds and Placeholder come before Venue so the venue made next starts on both.</summary>
    [Fact]
    public async Task Backgrounds_ThenPlaceholder_ThenTheVenueStep()
    {
        var cut = Render<SetupPage>();

        await cut.Find(".kh-setup-wizard__actions button").ClickAsync(new());
        Assert.Contains("Step 2 of 5", cut.Markup);
        Assert.NotEmpty(cut.FindAll(".kh-placeholder-image"));

        await cut.Find(".kh-setup-wizard__actions button").ClickAsync(new());
        Assert.Contains("Step 3 of 5", cut.Markup);
        Assert.NotEmpty(cut.FindAll("#venue-name"));
    }

    [Fact]
    public void WithAVenue_ResumesAtFFmpeg()
    {
        _venuesService.HasAnyAsync().Returns(true);
        // Only this test lands on the FFmpeg step, the one that needs these.
        var ffmpeg = Services.AddFFmpegSection();
        ffmpeg.CheckAsync().Returns(AppSettingsPageServices.Found());

        var cut = Render<SetupPage>();

        // Two steps (FFmpeg, Media), starting on the first.
        Assert.Contains("Step 1 of 2", cut.Markup);
        Assert.Empty(cut.FindAll("#venue-name"));
    }

    /// <summary>The first venue starts on what the Backgrounds and Placeholder steps chose, handed
    /// down by the page; nothing is kept in App Settings for later venues.</summary>
    [Fact]
    public async Task TheVenueItMakes_StartsOnTheChoicesMadeInTheEarlierSteps()
    {
        var created = CaptureCreatedVenue();
        var cut = Render<SetupPage>();

        await cut.InvokeAsync(() => cut.Find("#wizard-backgrounds-Advanced").Change(true));
        await ClickNextAsync(cut);

        await cut.InvokeAsync(() => cut.Find(".kh-media-picker .kh-combobox__input").Focus());
        await cut.InvokeAsync(() => cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == "Card").Click());
        await cut.InvokeAsync(() => cut.Find("#wizard-placeholder-scaling").Change("Fill"));
        await ClickNextAsync(cut);

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Equal(
            (ShippedVisualisationPlaylists.AdvancedId, _card.Id, ImageScaling.Fill),
            (created()!.Settings.VisualisationPlaylistId, created()!.Settings.BrandingImageMediaId, created()!.Settings.BrandingImageScaling));
        Assert.DoesNotContain(_appSettings.ReceivedCalls(), c => c.GetMethodInfo().Name.StartsWith("Save", StringComparison.Ordinal));
    }

    /// <summary>Straight through, the venue starts on Basic Backgrounds with no placeholder image.</summary>
    [Fact]
    public async Task TheVenueItMakes_LeftOnTheDefaults_StartsOnBasicWithNoImage()
    {
        var created = CaptureCreatedVenue();
        var cut = Render<SetupPage>();

        await ClickNextAsync(cut);
        await ClickNextAsync(cut);
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Equal(
            (ShippedVisualisationPlaylists.BasicId, (Guid?)null, (ImageScaling?)null),
            (created()!.Settings.VisualisationPlaylistId, created()!.Settings.BrandingImageMediaId, created()!.Settings.BrandingImageScaling));
        Assert.DoesNotContain(_appSettings.ReceivedCalls(), c => c.GetMethodInfo().Name.StartsWith("Save", StringComparison.Ordinal));
    }

    // The venue step moves on to FFmpeg, which needs its services.
    private Func<Venue?> CaptureCreatedVenue()
    {
        Services.AddFFmpegSection().CheckAsync().Returns(AppSettingsPageServices.Found());
        Venue? created = null;
        _venuesService.CreateAsync(Arg.Do<Venue>(v => created = v)).Returns(c => c.Arg<Venue>());
        return () => created;
    }

    private static Task ClickNextAsync(IRenderedComponent<SetupPage> cut)
        => cut.InvokeAsync(() => cut.Find(".kh-setup-wizard__actions button").ClickAsync(new()));
}
