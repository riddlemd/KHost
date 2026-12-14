using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>"Stop after the last lyric" in Edit Venue → Songs &amp; music → Playback: the venue's own seconds, shown and saved.</summary>
public class EditVenueDialogOutroStopTests : BunitContext
{
    // The dialog carries three pickers; only the break music one answers to the mode above it.
    private const string PlaylistSelector = ".kh-venue-settings__picker--break-music";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogOutroStopTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        _mediaPools.ListsPools();

        // Built before the Returns call: NSubstitute rejects a substitute created inside one.
        var library = Provider("Library", nameof(LibraryBreakMusicProviderStub));

        _breakMusic.Providers.Returns(new List<IBreakMusicProvider> { library });
        _breakMusic.ActiveProvider.Returns(library);
        _breakMusic.LibraryProvider.Returns(library);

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

        // The dialog lists QR sources from the manifests; none here, but it has to resolve.
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    private const string OutroStopSelector = "select#venue-outro-stop";

    [Fact]
    public void OutroStop_ANewVenueStartsOff()
        => Assert.Equal("0", Render().Find(OutroStopSelector).GetAttribute("value"));

    [Fact]
    public void OutroStop_AVenuesOwnIsWhatItSeesAgain()
        => Assert.Equal("4", Render(new Venue.VenueSettings { OutroStopSeconds = 4 }).Find(OutroStopSelector).GetAttribute("value"));

    [Fact]
    public void OutroStop_OffersOffThenEachSecondAfter()
        => Assert.Equal(["Off", "1 second after", "2 seconds after"],
            Render().FindAll($"{OutroStopSelector} option").Take(3).Select(o => o.TextContent.Trim()));

    [Fact]
    public async Task OutroStop_WhatTheHostPicksReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(OutroStopSelector).Change("3");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(3, saved?.Settings.OutroStopSeconds);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings? settings = null, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings ?? new Venue.VenueSettings() })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));

    private static IBreakMusicProvider Provider(string displayName, string sourceName)
    {
        var provider = Substitute.For<IBreakMusicProvider>();

        provider.DisplayName.Returns(displayName);
        provider.SourceName.Returns(sourceName);

        return provider;
    }

    /// <summary>Names the built-in provider's source key without referencing KHost.Domain's type.</summary>
    private sealed class LibraryBreakMusicProviderStub;
}
