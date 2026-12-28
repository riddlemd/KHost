using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.DataAccess.Services;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>What goes behind a song's words: a visualisation playlist, or black. There is no picker
/// of background clips any more. And what is drawn while nothing plays: another playlist, or the
/// placeholder image.</summary>
public class EditVenueDialogBackgroundTests : BunitContext
{
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();
    private readonly IVisualisationPlaylistService _visualisations = Substitute.For<IVisualisationPlaylistService>();
    private readonly VisualisationPlaylist _night = new() { Name = "Night" };
    private readonly VisualisationPlaylist _party = new() { Name = "Party" };

    public EditVenueDialogBackgroundTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        _mediaPools.ListsPools();
        _breakMusic.Providers.Returns(new List<IBreakMusicProvider>());

        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(_mediaPools);

        _visualisations.ListsPlaylists(_night, _party);
        Services.AddSingleton(_visualisations);

        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    [Fact]
    public void TheSection_OffersNoBackgroundClips()
    {
        var cut = Render(new Venue.VenueSettings());

        Assert.Empty(cut.FindAll(".kh-background-tile"));
        Assert.Empty(cut.FindAll("[id^='venue-background-']"));
        Assert.DoesNotContain("plain black", cut.Markup);
        Assert.DoesNotContain("background-still", cut.Markup);
        Assert.NotNull(VisualisationPicker(cut));
    }

    [Fact]
    public void ThePlaylist_IsNoneForAVenueThatWasNeverAsked()
        => Assert.Equal("", VisualisationPicker(Render(new Venue.VenueSettings())).GetAttribute("value"));

    [Fact]
    public void ThePlaylist_ShowsTheOneTheVenuePicked()
        => Assert.Equal("Party", VisualisationPicker(Render(new Venue.VenueSettings { VisualisationPlaylistId = _party.Id })).GetAttribute("value"));

    [Fact]
    public async Task PickingAPlaylist_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        VisualisationPicker(cut).Focus();
        cut.FindAll(".kh-combobox__option").Single(option => option.TextContent == "Night").Click();
        await cut.Find("form").SubmitAsync();

        Assert.Equal(_night.Id, saved!.Settings.VisualisationPlaylistId);
    }

    [Fact]
    public async Task ClearingThePlaylist_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { VisualisationPlaylistId = _night.Id }, venue => saved = venue);

        VisualisationPicker(cut).Input("");
        // Submit() does not wait: under load it queues behind the picker's debounced search and returns unsaved.
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.VisualisationPlaylistId);
    }

    [Fact]
    public void WhileNothingPlays_IsNoneForAVenueThatWasNeverAsked()
        => Assert.Equal("", IdlePicker(Render(new Venue.VenueSettings())).GetAttribute("value"));

    [Fact]
    public void WhileNothingPlays_ShowsThePlaylistTheVenuePicked()
        => Assert.Equal("Night", IdlePicker(Render(new Venue.VenueSettings { IdleVisualisationPlaylistId = _night.Id })).GetAttribute("value"));

    [Fact]
    public async Task WhileNothingPlays_PickingAPlaylist_ReachesTheVenueThatIsSaved_ApartFromTheSongs()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { VisualisationPlaylistId = _night.Id }, venue => saved = venue);

        IdlePicker(cut).Focus();
        cut.FindAll(".kh-combobox__option").Single(option => option.TextContent == "Party").Click();
        await cut.Find("form").SubmitAsync();

        Assert.Equal((_party.Id, _night.Id), (saved!.Settings.IdleVisualisationPlaylistId, saved.Settings.VisualisationPlaylistId));
    }

    [Fact]
    public async Task WhileNothingPlays_ClearingThePlaylist_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { IdleVisualisationPlaylistId = _night.Id }, venue => saved = venue);

        IdlePicker(cut).Input("");
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.IdleVisualisationPlaylistId);
    }

    /// <summary>Add Venue keeps the placeholder image while nothing plays.</summary>
    [Fact]
    public void ANewVenue_DrawsNoVisualisationWhileNothingPlays()
    {
        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Venue, (Venue?)null));

        Assert.Equal("", IdlePicker(cut).GetAttribute("value"));
        Assert.Equal("None: the placeholder image", IdlePicker(cut).GetAttribute("placeholder"));
    }

    /// <summary>Add Venue starts on the built-in Basic Backgrounds.</summary>
    [Fact]
    public void ANewVenue_StartsOnBasicBackgrounds()
    {
        _visualisations.ListsPlaylists(
            new() { Id = ShippedVisualisationPlaylists.BasicId, Name = "Basic Backgrounds" },
            new() { Id = ShippedVisualisationPlaylists.AdvancedId, Name = "Advanced Backgrounds" });

        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Venue, (Venue?)null));

        Assert.Equal("Basic Backgrounds", VisualisationPicker(cut).GetAttribute("value"));
    }

    private static AngleSharp.Dom.IElement VisualisationPicker(IRenderedComponent<EditVenueDialog> cut)
        => cut.FindAll(".kh-venue-settings__row")
            .Single(row => row.TextContent.Contains("Visualisation playlist"))
            .QuerySelector(".kh-combobox__input")!;

    private static AngleSharp.Dom.IElement IdlePicker(IRenderedComponent<EditVenueDialog> cut)
        => cut.FindAll(".kh-venue-settings__row")
            .Single(row => row.TextContent.Contains("While nothing plays"))
            .QuerySelector(".kh-combobox__input")!;

    private IRenderedComponent<EditVenueDialog> Render(
        Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps =>
        {
            ps.Add(p => p.IsOpen, true)
              .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings });

            if (onSave is not null)
                ps.Add(p => p.OnSave, onSave);
        });
}
