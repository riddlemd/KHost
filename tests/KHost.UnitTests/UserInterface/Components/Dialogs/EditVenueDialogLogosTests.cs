using System.Text.Json.Nodes;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Screen › Logos: the venue's logo and the host's, each a library picture (or one browsed
/// for) with a preview, saved as its own setting apart from the placeholder image.</summary>
public class EditVenueDialogLogosTests : BunitContext
{
    private const int VenueLogo = 0;
    private const int HostLogo = 1;

    private readonly IMediaUploader _uploader = Substitute.For<IMediaUploader>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IHostsService _hosts = Substitute.For<IHostsService>();
    private readonly Media _bar = new() { FilePath = "/karaoke/Images/bar.png", Title = "Bar logo", Type = MediaType.Image };
    private readonly Media _kj = new() { FilePath = "/karaoke/Images/kj.png", Title = "KJ logo", Type = MediaType.Image };
    private readonly Media _browsed = new() { FilePath = "/karaoke/Images/new.png", Title = "new", Type = MediaType.Image };

    public EditVenueDialogLogosTests()
    {
        this.AddKHostTestDefaults(media: _media);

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

        _media.ReadAllByTypesAsync(Arg.Any<MediaType[]>()).Returns(new List<Media> { _bar, _kj });
        _uploader.ExtensionsFor(Arg.Any<IEnumerable<MediaType>>()).Returns([".png"]);
        _uploader.TypeFor(Arg.Any<string>(), Arg.Any<IEnumerable<MediaType>>()).Returns(MediaType.Image);
        _uploader.MaxBytesFor(MediaType.Image).Returns(1024);
        _uploader.AddAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<MediaType>(), Arg.Any<CancellationToken>())
            .Returns(_browsed);

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualisations);
        Services.AddSingleton(_uploader);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(plugins);
        Services.AddSingleton(_hosts);
    }

    [Fact]
    public void TheSection_HasAVenueLogoAndAHostLogoPicker_EachSayingNoneUntilPicked()
    {
        var cut = Render();

        var section = Logos(cut);
        Assert.Equal(["Venue logo", "Host logo"], section.QuerySelectorAll(".kh-logo-picker > .kh-form-label").Select(LabelText));
        Assert.All(section.QuerySelectorAll(".kh-combobox__input"), input =>
        {
            Assert.Equal("None", input.GetAttribute("placeholder"));
            Assert.Equal("", input.GetAttribute("value"));
        });
        Assert.Empty(section.QuerySelectorAll(".kh-logo-picker__image"));
        // No scaling: a logo is drawn at its own shape.
        Assert.Empty(section.QuerySelectorAll("select"));
    }

    [Fact]
    public void ThePickers_OfferPicturesOnly()
    {
        Render();

        _media.Received().ReadAllByTypesAsync(Arg.Is<MediaType[]>(t => t.SequenceEqual(new[] { MediaType.Image })));
        _media.DidNotReceive().ReadAllByTypesAsync(Arg.Is<MediaType[]>(t => !t.SequenceEqual(new[] { MediaType.Image })));
    }

    [Fact]
    public async Task PickingAVenueLogo_ReachesTheVenueThatIsSaved_AndNothingElse()
    {
        Venue? saved = null;
        var cut = Render(onSave: venue => saved = venue);

        Pick(cut, VenueLogo, "Bar logo");
        await cut.Find("form").SubmitAsync();

        Assert.Equal((_bar.Id, (Guid?)null, (Guid?)null),
            (saved!.Settings.VenueLogoMediaId, saved.Settings.HostLogoMediaId, saved.Settings.BrandingImageMediaId));
    }

    [Fact]
    public async Task PickingAHostLogo_ReachesTheVenueThatIsSaved_AndNothingElse()
    {
        Venue? saved = null;
        var cut = Render(onSave: venue => saved = venue);

        Pick(cut, HostLogo, "KJ logo");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(((Guid?)null, _kj.Id, (Guid?)null),
            (saved!.Settings.VenueLogoMediaId, saved.Settings.HostLogoMediaId, saved.Settings.BrandingImageMediaId));
    }

    [Fact]
    public async Task BrowsingForAHostLogo_AddsItAndPicksIt()
    {
        Venue? saved = null;
        var cut = Render(onSave: venue => saved = venue);

        // The placeholder image's Browse comes first, then the venue logo's, then the host logo's.
        cut.FindComponents<InputFile>()[2].UploadFiles(InputFileContent.CreateFromBinary([1, 2, 3], "new.png"));
        cut.WaitForAssertion(() => Assert.Equal("new", Pickers(cut)[HostLogo].GetAttribute("value")));
        await cut.Find("form").SubmitAsync();

        Assert.Equal(((Guid?)null, _browsed.Id), (saved!.Settings.VenueLogoMediaId, saved.Settings.HostLogoMediaId));
    }

    [Fact]
    public void ALogoPicked_IsPreviewed()
    {
        var cut = Render();

        Pick(cut, HostLogo, "KJ logo");

        var image = Assert.Single(Logos(cut).QuerySelectorAll(".kh-logo-picker__image"));
        Assert.Equal($"/media/image/{_kj.Id}", image.GetAttribute("src"));
        Assert.Equal("Host logo", image.GetAttribute("alt"));
    }

    [Fact]
    public void TheVenuesLogos_ArePreviewedAsItOpens_EachInItsOwnRow()
    {
        var cut = Render(new Venue
        {
            Name = "The Lounge",
            Settings = new Venue.VenueSettings { VenueLogoMediaId = _bar.Id, HostLogoMediaId = _kj.Id },
        });

        var rows = Logos(cut).QuerySelectorAll(".kh-logo-picker");
        Assert.Equal($"/media/image/{_bar.Id}", rows[VenueLogo].QuerySelector(".kh-logo-picker__image")!.GetAttribute("src"));
        Assert.Equal($"/media/image/{_kj.Id}", rows[HostLogo].QuerySelector(".kh-logo-picker__image")!.GetAttribute("src"));
        Assert.Equal(["Bar logo", "KJ logo"], Pickers(cut).Select(p => p.GetAttribute("value")));
    }

    /// <summary>Clearing a picker is how a logo goes back to none.</summary>
    [Fact]
    public async Task ClearingAVenueLogo_SavesNone()
    {
        Venue? saved = null;
        var cut = Render(new Venue { Name = "The Lounge", Settings = new Venue.VenueSettings { VenueLogoMediaId = _bar.Id } },
            venue => saved = venue);

        Pickers(cut)[VenueLogo].Input("");
        cut.WaitForAssertion(() => Assert.Empty(Logos(cut).QuerySelectorAll(".kh-logo-picker__image")));
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.VenueLogoMediaId);
    }

    /// <summary>A host keeps their own logo through their overrides: the row says so, and only that row.</summary>
    [Fact]
    public void WithAHostKeepingTheirOwnHostLogo_OnlyThatRowCarriesTheirTag()
    {
        var mike = Guid.NewGuid();
        var overrides = new JsonObject { [nameof(Venue.VenueSettings.HostLogoMediaId)] = _kj.Id.ToString() };
        _hosts.Selected.Returns(new HostSelection(mike, "Mike", overrides));
        _hosts.ReadOverridesAsync(mike).Returns(_ => Task.FromResult((JsonObject)overrides.DeepClone()));

        var cut = Render();

        var rows = Logos(cut).QuerySelectorAll(".kh-logo-picker");
        Assert.Equal("HostLogoMediaId", rows[HostLogo].QuerySelector(".kh-host-tag--host")!.GetAttribute("data-host-field"));
        Assert.Null(rows[VenueLogo].QuerySelector(".kh-host-tag"));
        Assert.Equal("KJ logo", Pickers(cut)[HostLogo].GetAttribute("value"));
    }

    private static void Pick(IRenderedComponent<EditVenueDialog> cut, int logo, string title)
    {
        Pickers(cut)[logo].Focus();
        cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == title).Click();
    }

    private static List<AngleSharp.Dom.IElement> Pickers(IRenderedComponent<EditVenueDialog> cut)
        => [.. Logos(cut).QuerySelectorAll(".kh-combobox__input")];

    private static AngleSharp.Dom.IElement Logos(IRenderedComponent<EditVenueDialog> cut)
        => cut.FindAll(".kh-venue-settings__section")
            .Single(s => s.QuerySelector(".kh-venue-settings__section-title") is { } t && LabelText(t) == "Logos");

    private static string LabelText(AngleSharp.Dom.IElement label)
        => label.ChildNodes.Where(n => n.NodeType == AngleSharp.Dom.NodeType.Text)
            .Select(n => n.TextContent.Trim()).FirstOrDefault(t => t.Length > 0) ?? label.TextContent.Trim();

    private IRenderedComponent<EditVenueDialog> Render(Venue? venue = null, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps =>
        {
            ps.Add(p => p.IsOpen, true)
              .Add(p => p.Venue, venue ?? new Venue { Name = "The Lounge" });

            if (onSave is not null)
                ps.Add(p => p.OnSave, onSave);
        });
}
