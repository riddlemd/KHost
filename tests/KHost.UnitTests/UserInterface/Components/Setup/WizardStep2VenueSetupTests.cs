using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Services;
using KHost.UserInterface.Components.Setup;
using KHost.UserInterface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Setup;

/// <summary>The wizard's own venue: it starts on the playlist and placeholder image the earlier steps
/// chose, handed down by the setup page, rather than black and blank.</summary>
public class WizardStep2VenueSetupTests : BunitContext
{
    private readonly IVenuesService _venuesService = Substitute.For<IVenuesService>();

    public WizardStep2VenueSetupTests()
    {
        Services.AddSingleton(_venuesService);
        _venuesService.CreateAsync(Arg.Any<Venue>()).Returns(c => c.Arg<Venue>());
    }

    [Theory]
    [InlineData(VenueBackgrounds.Basic)]
    [InlineData(VenueBackgrounds.Advanced)]
    public async Task OnNext_CreatesTheVenue_OnThePlaylistHanded(VenueBackgrounds chosen)
    {
        var expected = chosen == VenueBackgrounds.Advanced ? ShippedVisualisationPlaylists.AdvancedId : ShippedVisualisationPlaylists.BasicId;
        var cut = Render<WizardStep2VenueSetup>(ps => ps.Add(p => p.Backgrounds, chosen));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await _venuesService.Received(1).CreateAsync(Arg.Is<Venue>(v => v.Settings.VisualisationPlaylistId == expected));
    }

    [Fact]
    public async Task OnNext_CreatesTheVenue_WithThePlaceholderImageHanded()
    {
        var image = Guid.NewGuid();
        var cut = Render<WizardStep2VenueSetup>(ps => ps
            .Add(p => p.PlaceholderImageId, image)
            .Add(p => p.PlaceholderImageScaling, ImageScaling.Fill));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await _venuesService.Received(1).CreateAsync(Arg.Is<Venue>(v =>
            v.Settings.BrandingImageMediaId == image && v.Settings.BrandingImageScaling == ImageScaling.Fill));
    }

    /// <summary>The wizard's venue keeps the placeholder image while nothing plays.</summary>
    [Fact]
    public async Task OnNext_CreatesTheVenue_DrawingNoVisualisationWhileNothingPlays()
    {
        var cut = Render<WizardStep2VenueSetup>(ps => ps.Add(p => p.Backgrounds, VenueBackgrounds.Advanced));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await _venuesService.Received(1).CreateAsync(Arg.Is<Venue>(v =>
            v.Settings.IdleScreen == IdleScreen.PlaceholderImage && v.Settings.IdleVisualisationPlaylistId == null));
    }

    /// <summary>A scaling with no image to scale is not kept on the venue.</summary>
    [Fact]
    public async Task OnNext_WithNoImage_KeepsNoScaling()
    {
        var cut = Render<WizardStep2VenueSetup>(ps => ps.Add(p => p.PlaceholderImageScaling, ImageScaling.Fill));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await _venuesService.Received(1).CreateAsync(Arg.Is<Venue>(v =>
            v.Settings.BrandingImageMediaId == null && v.Settings.BrandingImageScaling == null));
    }
}
