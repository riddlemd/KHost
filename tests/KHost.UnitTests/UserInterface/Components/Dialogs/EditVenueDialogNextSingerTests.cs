using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>What the "Up next" card is drawn over, chosen under General.</summary>
public class EditVenueDialogNextSingerTests : BunitContext
{
    private const string BackgroundSelector = "#venue-next-singer-background";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogNextSingerTests()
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

        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        Services.AddSingleton(visualisations);

        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    [Fact]
    public void AVenueThatNeverChose_OpensOnThePlaceholderImage()
    {
        var cut = Render(new Venue.VenueSettings());

        Assert.Equal(nameof(NextSingerBackground.Over), cut.Find(BackgroundSelector).GetAttribute("value"));
    }

    [Fact]
    public void OffersEachBackgroundUnderItsOwnName()
    {
        var cut = Render(new Venue.VenueSettings());

        var offered = cut.FindAll($"{BackgroundSelector} option").Select(option => (option.GetAttribute("value"), option.TextContent.Trim()));

        Assert.Equal(
        [
            (nameof(NextSingerBackground.Over), "Placeholder image"),
            (nameof(NextSingerBackground.Blackout), "Black"),
            (nameof(NextSingerBackground.Visualisation), "A visualisation"),
        ], offered);
    }

    [Theory]
    [InlineData(NextSingerBackground.Blackout)]
    [InlineData(NextSingerBackground.Visualisation)]
    public async Task PickingABackground_ReachesTheSavedVenue(NextSingerBackground picked)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(BackgroundSelector).Change(picked.ToString());
        await cut.Find("form").SubmitAsync();

        Assert.NotNull(saved);
        Assert.Equal(picked, saved!.Settings.NextSingerBackground);
    }

    [Fact]
    public async Task PickingThePlaceholderImageBack_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { NextSingerBackground = NextSingerBackground.Blackout }, venue => saved = venue);

        Assert.Equal(nameof(NextSingerBackground.Blackout), cut.Find(BackgroundSelector).GetAttribute("value"));
        cut.Find(BackgroundSelector).Change(nameof(NextSingerBackground.Over));
        await cut.Find("form").SubmitAsync();

        Assert.NotNull(saved);
        Assert.Equal(NextSingerBackground.Over, saved!.Settings.NextSingerBackground);
    }

    private const string AutoAnnounceSelector = "#venue-auto-announce-next-singer";

    [Fact]
    public void PuttingWhoIsUpOnByItself_IsOffUntilTurnedOn()
        => Assert.False(Render(new Venue.VenueSettings()).Find(AutoAnnounceSelector).HasAttribute("checked"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PuttingWhoIsUpOnByItself_ReachesTheSavedVenue(bool on)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { AutoAnnounceNextSinger = !on }, venue => saved = venue);

        cut.Find(AutoAnnounceSelector).Change(on);
        await cut.Find("form").SubmitAsync();

        Assert.NotNull(saved);
        Assert.Equal(on, saved!.Settings.AutoAnnounceNextSinger);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
