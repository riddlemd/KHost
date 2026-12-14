using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The mode is App Settings'; a venue picks its playlist (only for the mode that plays one)
/// and what a singer's song does to the bed.</summary>
public class EditVenueDialogBreakMusicTests : BunitContext
{
    // The dialog carries three pickers; only the break music one answers to the mode above it.
    private const string PlaylistSelector = ".kh-venue-settings__picker--break-music";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogBreakMusicTests()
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

    [Fact]
    public void TheSection_OffersNoModeToPick()
        => Assert.Empty(Render().FindAll("#venue-break-music-mode"));

    [Fact]
    public void ActiveModeIsTheHostsPlaylists_OffersAPlaylist()
    {
        var cut = Render();

        Assert.NotEmpty(cut.FindAll(PlaylistSelector));
    }

    /// <summary>A playlist applies to the mode the host's playlists feed, not who renders audio.</summary>
    [Fact]
    public void ActiveModeBringsItsOwnMusic_OffersNoPlaylist()
    {
        var library = Provider("Library", nameof(LibraryBreakMusicProviderStub));
        var jukebox = Provider("Jukebox", "JukeboxProvider");
        _breakMusic.Providers.Returns(new List<IBreakMusicProvider> { library, jukebox });
        _breakMusic.LibraryProvider.Returns(library);
        _breakMusic.ActiveProvider.Returns(jukebox);

        Assert.Empty(Render().FindAll(PlaylistSelector));
    }

    private const string DuringSongSelector = "select#venue-break-music-during-song";

    [Fact]
    public void DuringSong_ANewVenueStartsOnTheSameTrack()
        => Assert.Equal(nameof(BreakMusicDuringSong.SameTrack), Render().Find(DuringSongSelector).GetAttribute("value"));

    [Fact]
    public void DuringSong_AVenuesOwnChoiceIsWhatItSeesAgain()
    {
        var cut = Render(new Venue.VenueSettings { BreakMusicDuringSong = BreakMusicDuringSong.NewTrack });

        Assert.Equal(nameof(BreakMusicDuringSong.NewTrack), cut.Find(DuringSongSelector).GetAttribute("value"));
    }

    /// <summary>Offered whatever plays the music: the choice is about the bed, not the playlist.</summary>
    [Fact]
    public void DuringSong_OfferedWhenTheModeBringsItsOwnMusic()
    {
        var jukebox = Provider("Jukebox", "JukeboxProvider");
        _breakMusic.ActiveProvider.Returns(jukebox);

        Assert.NotEmpty(Render().FindAll(DuringSongSelector));
    }

    [Fact]
    public void DuringSong_EachChoiceSaysWhatHappens()
    {
        var labels = Render().FindAll($"{DuringSongSelector} option").Select(o => o.TextContent.Trim()).ToList();

        Assert.Equal(
            ["Stop it, then carry on with the same track", "Stop it, then play a new track", "Keep it playing, silent"],
            labels);
    }

    [Theory]
    [InlineData(BreakMusicDuringSong.NewTrack)]
    [InlineData(BreakMusicDuringSong.KeepPlayingSilent)]
    public async Task DuringSong_WhatTheHostPicksReachesTheSavedVenue(BreakMusicDuringSong choice)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(DuringSongSelector).Change(choice.ToString());
        await cut.Find("form").SubmitAsync();

        Assert.Equal(choice, saved?.Settings.BreakMusicDuringSong);
    }

    private const string FadeSelector = "select#venue-break-music-fade";

    [Fact]
    public void Fade_AVenuesOwnIsWhatItSeesAgain()
        => Assert.Equal("3", Render(new Venue.VenueSettings { BreakMusicFadeSeconds = 3 }).Find(FadeSelector).GetAttribute("value"));

    [Fact]
    public async Task Fade_WhatTheHostPicksReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(FadeSelector).Change("0.5");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(0.5, saved?.Settings.BreakMusicFadeSeconds);
    }

    private const string CrossfadeSelector = "input#venue-break-music-crossfade";

    [Fact]
    public void Crossfade_ANewVenueStartsOff()
        => Assert.False(Render().Find(CrossfadeSelector).HasAttribute("checked"));

    [Fact]
    public void Crossfade_IsCalledSingerBreakCrossfade()
        => Assert.Contains("Singer break crossfade", Render().Find(CrossfadeSelector).Closest("label")!.TextContent);

    [Fact]
    public void Crossfade_AVenueThatHasItOnSeesItOn()
        => Assert.True(Render(new Venue.VenueSettings { CrossfadeIntoBreakMusic = true }).Find(CrossfadeSelector).HasAttribute("checked"));

    [Fact]
    public async Task Crossfade_TurnedOnReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(CrossfadeSelector).Change(true);
        await cut.Find("form").SubmitAsync();

        Assert.True(saved?.Settings.CrossfadeIntoBreakMusic);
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
