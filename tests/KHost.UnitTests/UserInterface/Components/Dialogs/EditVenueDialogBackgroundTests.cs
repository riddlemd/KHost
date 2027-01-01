using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.DataAccess.Services;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>What goes behind a song's words: a visualization playlist, or black. There is no picker
/// of background clips any more. And what shows while nothing plays: the placeholder image, a
/// visualization from another playlist, or a blank screen.</summary>
public class EditVenueDialogBackgroundTests : BunitContext
{
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();
    private readonly IVisualisationPlaylistService _visualizations = Substitute.For<IVisualisationPlaylistService>();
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

        _visualizations.ListsPlaylists(_night, _party);
        Services.AddSingleton(_visualizations);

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
        Assert.NotNull(VisualizationPicker(cut));
    }

    [Fact]
    public void ThePlaylist_IsNoneForAVenueThatWasNeverAsked()
        => Assert.Equal("", VisualizationPicker(Render(new Venue.VenueSettings())).GetAttribute("value"));

    [Fact]
    public void ThePlaylist_ShowsTheOneTheVenuePicked()
        => Assert.Equal("Party", VisualizationPicker(Render(new Venue.VenueSettings { VisualisationPlaylistId = _party.Id })).GetAttribute("value"));

    [Fact]
    public async Task PickingAPlaylist_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        VisualizationPicker(cut).Focus();
        cut.FindAll(".kh-combobox__option").Single(option => option.TextContent == "Night").Click();
        await cut.Find("form").SubmitAsync();

        Assert.Equal(_night.Id, saved!.Settings.VisualisationPlaylistId);
    }

    [Fact]
    public async Task ClearingThePlaylist_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { VisualisationPlaylistId = _night.Id }, venue => saved = venue);

        VisualizationPicker(cut).Input("");
        // Submit() does not wait: under load it queues behind the picker's debounced search and returns unsaved.
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.VisualisationPlaylistId);
    }

    [Fact]
    public void WhileNothingPlays_OffersThePlaceholderImageAVisualizationOrBlank()
        => Assert.Equal(
            ["Placeholder image", "Visualization", "Blank"],
            IdleScreenSelect(Render(new Venue.VenueSettings())).QuerySelectorAll("option").Select(option => option.TextContent.Trim()));

    [Fact]
    public void WhileNothingPlays_IsThePlaceholderImageForAVenueThatWasNeverAsked()
        => Assert.Equal(nameof(IdleScreen.PlaceholderImage), IdleScreenSelect(Render(new Venue.VenueSettings())).GetAttribute("value"));

    [Theory]
    [InlineData(IdleScreen.PlaceholderImage, false)]
    [InlineData(IdleScreen.Visualization, true)]
    [InlineData(IdleScreen.Blank, false)]
    public void TheIdlePlaylist_ShowsOnlyForAVisualization(IdleScreen choice, bool shown)
        => Assert.Equal(shown, IdlePlaylistRow(Render(new Venue.VenueSettings { IdleScreen = choice, IdleVisualisationPlaylistId = _night.Id })) is not null);

    [Fact]
    public void ChoosingAVisualization_ShowsTheIdlePlaylist()
    {
        var cut = Render(new Venue.VenueSettings());

        IdleScreenSelect(cut).Change(nameof(IdleScreen.Visualization));

        Assert.NotNull(IdlePlaylistRow(cut));
    }

    [Theory]
    [InlineData(IdleScreen.Blank)]
    [InlineData(IdleScreen.PlaceholderImage)]
    public async Task ChoosingWhatShowsWhileNothingPlays_ReachesTheVenueThatIsSaved(IdleScreen choice)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { IdleScreen = IdleScreen.Visualization }, venue => saved = venue);

        IdleScreenSelect(cut).Change(choice.ToString());
        await cut.Find("form").SubmitAsync();

        Assert.Equal(choice, saved!.Settings.IdleScreen);
    }

    [Fact]
    public void TheIdlePlaylist_ShowsThePlaylistTheVenuePicked()
        => Assert.Equal("Night", IdlePicker(Render(new Venue.VenueSettings { IdleScreen = IdleScreen.Visualization, IdleVisualisationPlaylistId = _night.Id })).GetAttribute("value"));

    [Fact]
    public void TheIdlePlaylist_IsNoneUntilOneIsPicked()
    {
        var cut = Render(new Venue.VenueSettings { IdleScreen = IdleScreen.Visualization });

        Assert.Equal(("", "None: the placeholder image"), (IdlePicker(cut).GetAttribute("value"), IdlePicker(cut).GetAttribute("placeholder")));
    }

    [Fact]
    public async Task TheIdlePlaylist_PickingOne_ReachesTheVenueThatIsSaved_ApartFromTheSongs()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { IdleScreen = IdleScreen.Visualization, VisualisationPlaylistId = _night.Id }, venue => saved = venue);

        IdlePicker(cut).Focus();
        cut.FindAll(".kh-combobox__option").Single(option => option.TextContent == "Party").Click();
        await cut.Find("form").SubmitAsync();

        Assert.Equal((_party.Id, _night.Id), (saved!.Settings.IdleVisualisationPlaylistId, saved.Settings.VisualisationPlaylistId));
    }

    [Fact]
    public async Task TheIdlePlaylist_Clearing_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { IdleScreen = IdleScreen.Visualization, IdleVisualisationPlaylistId = _night.Id }, venue => saved = venue);

        IdlePicker(cut).Input("");
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.IdleVisualisationPlaylistId);
    }

    [Fact]
    public void CdgSongs_OfferTheDiscsOwnBackgroundOrTheVenues()
        => Assert.Equal(
            ["The disc's own background", "The venue's background"],
            CdgBackgroundSelect(Render(new Venue.VenueSettings())).QuerySelectorAll("option").Select(option => option.TextContent.Trim()));

    /// <summary>A venue saved before the choice existed reads the zero value: today's look.</summary>
    [Fact]
    public void CdgSongs_KeepTheDiscsOwnBackgroundForAVenueThatWasNeverAsked()
        => Assert.Equal(nameof(CdgBackground.KeepDisc), CdgBackgroundSelect(Render(new Venue.VenueSettings())).GetAttribute("value"));

    [Fact]
    public void CdgSongs_ShowTheChoiceTheVenueMade()
        => Assert.Equal(nameof(CdgBackground.ShowVenue),
            CdgBackgroundSelect(Render(new Venue.VenueSettings { CdgBackground = CdgBackground.ShowVenue })).GetAttribute("value"));

    [Fact]
    public void CdgSongs_SayItIsTheLocalScreensAlone()
    {
        var row = CdgBackgroundSelect(Render(new Venue.VenueSettings())).Closest(".kh-venue-settings__row")!;

        Assert.Contains("local screen only", row.QuerySelector(".kh-note")!.TextContent);
    }

    [Theory]
    [InlineData(CdgBackground.ShowVenue, CdgBackground.KeepDisc)]
    [InlineData(CdgBackground.KeepDisc, CdgBackground.ShowVenue)]
    public async Task ChoosingWhatACdgPlaysOver_ReachesTheVenueThatIsSaved(CdgBackground choice, CdgBackground before)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { CdgBackground = before }, venue => saved = venue);

        CdgBackgroundSelect(cut).Change(choice.ToString());
        await cut.Find("form").SubmitAsync();

        Assert.Equal(choice, saved!.Settings.CdgBackground);
    }

    /// <summary>Add Venue keeps the placeholder image while nothing plays.</summary>
    [Fact]
    public void ANewVenue_ShowsThePlaceholderImageWhileNothingPlays()
    {
        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Venue, (Venue?)null));

        Assert.Equal(nameof(IdleScreen.PlaceholderImage), IdleScreenSelect(cut).GetAttribute("value"));
        Assert.Null(IdlePlaylistRow(cut));
    }

    /// <summary>Add Venue starts on the built-in Basic Backgrounds.</summary>
    [Fact]
    public void ANewVenue_StartsOnBasicBackgrounds()
    {
        _visualizations.ListsPlaylists(
            new() { Id = ShippedVisualizationPlaylists.BasicId, Name = "Basic Backgrounds" },
            new() { Id = ShippedVisualizationPlaylists.AdvancedId, Name = "Advanced Backgrounds" });

        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Venue, (Venue?)null));

        Assert.Equal("Basic Backgrounds", VisualizationPicker(cut).GetAttribute("value"));
    }

    private static AngleSharp.Dom.IElement VisualizationPicker(IRenderedComponent<EditVenueDialog> cut)
        => cut.FindAll(".kh-venue-settings__row")
            .Single(row => row.TextContent.Contains("Visualization playlist"))
            .QuerySelector(".kh-combobox__input")!;

    private static AngleSharp.Dom.IElement IdleScreenSelect(IRenderedComponent<EditVenueDialog> cut)
        => cut.Find("#venue-idle-screen");

    private static AngleSharp.Dom.IElement CdgBackgroundSelect(IRenderedComponent<EditVenueDialog> cut)
        => cut.Find("#venue-cdg-background");

    private static AngleSharp.Dom.IElement? IdlePlaylistRow(IRenderedComponent<EditVenueDialog> cut)
        => cut.FindAll(".kh-venue-settings__row").SingleOrDefault(row => row.TextContent.Contains("Idle visualization playlist"));

    private static AngleSharp.Dom.IElement IdlePicker(IRenderedComponent<EditVenueDialog> cut)
        => IdlePlaylistRow(cut)!.QuerySelector(".kh-combobox__input")!;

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
