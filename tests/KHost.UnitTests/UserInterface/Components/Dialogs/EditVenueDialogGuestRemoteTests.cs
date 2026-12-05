using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Whether guests on their phones see the queue. Signing up itself is the queue's lock
/// (<see cref="KHost.Domain.Services.IRemoteSignups"/>), not a venue setting.</summary>
public class EditVenueDialogGuestRemoteTests : BunitContext
{
    private const string QueueSelector = "#venue-show-queue-to-guests";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogGuestRemoteTests()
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

        // The dialog reads the visualisation playlists as it opens; none is all these need.
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        Services.AddSingleton(visualisations);

        // The dialog reads the venue's background folder on open; an empty pack is the
        // shape a venue that has never chosen one has.

        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    /// <summary>The queue switch defaults on: a venue never asked must show it on, not the bool's
    /// own default, or a host opening the dialog would save it off.</summary>
    [Fact]
    public void AVenueNeverAsked_ShowsTheQueueSwitchOn()
        => Assert.True(Render(new Venue.VenueSettings()).Find(QueueSelector).HasAttribute("checked"));

    /// <summary>Sign-ups are the queue's lock now, open at every launch: a venue no longer keeps a
    /// switch for them.</summary>
    [Fact]
    public void TheVenueHasNoSignupsSwitch()
    {
        var cut = Render(new Venue.VenueSettings());

        Assert.Empty(cut.FindAll("#venue-allow-guest-remote"));
        Assert.DoesNotContain("Let guests sign up", cut.Markup);
    }

    /// <summary>Read into the model but never saved back, this would look right and never take.</summary>
    [Fact]
    public async Task HidingTheQueue_ReachesTheVenueThatIsSaved()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(QueueSelector).Change(false);
        await cut.Find("form").SubmitAsync();

        Assert.NotNull(saved);
        Assert.False(saved!.Settings.ShowQueueToGuests);
    }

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
