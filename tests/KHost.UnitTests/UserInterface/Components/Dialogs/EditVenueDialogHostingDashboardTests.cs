using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>How the console works at this venue (or for tonight's host), in Edit Venue's
/// Hosting Dashboard section: what was App Settings → Hosting Dashboard.</summary>
public class EditVenueDialogHostingDashboardTests : BunitContext
{
    private const string SongControlsSelector = "select#venue-song-control-style";

    public EditVenueDialogHostingDashboardTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();
        var breakMusic = Substitute.For<IBreakMusicService>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider>());

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(mediaPools);

        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        Services.AddSingleton(visualisations);

        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    // --- Song controls ---

    /// <summary>Sliders for a venue that never chose, with the App Settings page's two shapes.</summary>
    [Fact]
    public void SongControls_OffersSlidersAndDials_SlidersForAVenueThatNeverChose()
    {
        var cut = Render(new Venue.VenueSettings());

        var options = cut.FindAll($"{SongControlsSelector} option");

        Assert.Equal(["Sliders", "Dials"], options.Select(o => o.TextContent.Trim()));
        Assert.Equal(nameof(SongControlStyle.Sliders), cut.Find(SongControlsSelector).GetAttribute("value"));
    }

    [Theory]
    [InlineData(SongControlStyle.Sliders, SongControlStyle.Dials)]
    [InlineData(SongControlStyle.Dials, SongControlStyle.Sliders)]
    public async Task SongControls_Changed_ReachesTheSavedVenue(SongControlStyle was, SongControlStyle now)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { SongControlStyle = was }, venue => saved = venue);
        Assert.Equal(was.ToString(), cut.Find(SongControlsSelector).GetAttribute("value"));

        cut.Find(SongControlsSelector).Change(now.ToString());
        await cut.Find("form").SubmitAsync();

        Assert.Equal(now, saved!.Settings.SongControlStyle);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
