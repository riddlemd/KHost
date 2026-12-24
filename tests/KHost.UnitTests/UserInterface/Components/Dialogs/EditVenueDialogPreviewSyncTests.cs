using System.Text.Json.Nodes;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>What Edit Venue's two previews (Screen layout, "Up next") are sent when a control that
/// writes the venue without the form hearing changes it: a color, the theme preset, a logo. Both previews share screen-preview.js; every "post" is recorded.</summary>
public class EditVenueDialogPreviewSyncTests : BunitContext
{
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly Media _card = new() { FilePath = "/karaoke/Images/card.png", Title = "Card", Type = MediaType.Image };
    private readonly BunitJSModuleInterop _preview;

    public EditVenueDialogPreviewSyncTests()
    {
        this.AddKHostTestDefaults(media: _media);
        _preview = JSInterop.SetupModule("/js/screen-preview.js");
        _preview.Mode = JSRuntimeMode.Loose;

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();
        var breakMusic = Substitute.For<IBreakMusicService>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider>());
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        var uploader = Substitute.For<IMediaUploader>();
        uploader.ExtensionsFor(Arg.Any<IEnumerable<MediaType>>()).Returns([".png"]);
        _media.ReadAllByTypesAsync(Arg.Any<MediaType[]>()).Returns(new List<Media> { _card });

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(uploader);
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualisations);
        Services.AddSingleton(plugins);
    }

    [Fact]
    public void ACardColor_IsSentToThePreviews()
    {
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotEmpty(Posts()));

        cut.Find("#venue-color-next-panel").Change("#123456");

        cut.WaitForAssertion(() => Assert.Contains(Posts(), p => p.Contains("#123456", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void AMarqueeColor_IsSentToThePreviews()
    {
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotEmpty(Posts()));

        cut.Find("#marquee-background").Change("#654321");

        cut.WaitForAssertion(() => Assert.Contains(Posts(), p => p.Contains("#654321", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void AThemePreset_IsSentToThePreviews()
    {
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotEmpty(Posts()));
        var before = Posts().Count;

        cut.Find("#venue-theme-preset").Change("pub");

        cut.WaitForAssertion(() => Assert.True(Posts().Count > before));
    }

    /// <summary>The previews draw the Venue logo from its own setting (no longer the placeholder image).</summary>
    [Fact]
    public void AVenueLogo_IsSentToThePreviews()
    {
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotEmpty(Posts()));

        PickCard(cut, logo: 0);

        cut.WaitForAssertion(() => Assert.Contains(Posts(), p => p.Contains("\"venue-logo\"", StringComparison.Ordinal)
            && p.Contains($"/media/image/{_card.Id}", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void AHostLogo_IsSentToThePreviews()
    {
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotEmpty(Posts()));

        PickCard(cut, logo: 1);

        cut.WaitForAssertion(() => Assert.Contains(Posts(), p => p.Contains("\"host-logo\"", StringComparison.Ordinal)
            && p.Contains($"/media/image/{_card.Id}", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Picks the card in one of the Logos section's pickers (0 venue, 1 host).</summary>
    private static void PickCard(IRenderedComponent<EditVenueDialog> cut, int logo)
    {
        cut.FindAll(".kh-logo-picker .kh-combobox__input")[logo].Focus();
        cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == "Card").Click();
    }

    private List<string> Posts()
        => [.. _preview.Invocations
            .Where(i => i.Identifier == "post")
            .Select(i => string.Join(" ", i.Arguments.OfType<JsonNode>().Select(a => a.ToJsonString())))];

    private IRenderedComponent<EditVenueDialog> Render()
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = new Venue.VenueSettings() }));
}
