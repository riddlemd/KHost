using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The rows that moved from App Settings to Edit Venue → Songs &amp; music → Lyrics (lead-in grace,
/// dynamic lead-ins and their pause, the offset on Now Playing): each shows the venue's own value, and
/// what the host picks reaches the saved venue.</summary>
public class EditVenueDialogLyricsTests : BunitContext
{
    // The dialog carries three pickers; only the break music one answers to the mode above it.
    private const string PlaylistSelector = ".kh-venue-settings__picker--break-music";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogLyricsTests()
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

        // The dialog reads the visualization playlists as it opens; none is all these need.
        var visualizations = Substitute.For<IVisualisationPlaylistService>();
        visualizations.ListsPlaylists();
        Services.AddSingleton(visualizations);

        // The dialog reads the venue's background folder on open; an empty pack is the
        // shape a venue that has never chosen one has.

        // The dialog lists QR sources from the manifests; none here, but it has to resolve.
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    private const string LeadInGrace = "select#venue-lead-in-grace";
    private const string DynamicLeadIns = "input#venue-dynamic-lead-ins";
    private const string LeadInPause = "select#venue-dynamic-lead-in-pause";
    private const string ShowOffset = "input#venue-show-lyrics-offset";

    // --- Lead-in grace ---

    [Fact]
    public void LeadInGrace_OffersOffFiveAndTen_AndANewVenueStartsOff()
    {
        var cut = Render();

        Assert.Equal(["Off", "5 seconds", "10 seconds"], cut.FindAll($"{LeadInGrace} option").Select(o => o.TextContent.Trim()));
        Assert.Equal(["0", "5", "10"], cut.FindAll($"{LeadInGrace} option").Select(o => o.GetAttribute("value")));
        Assert.Equal("0", cut.Find(LeadInGrace).GetAttribute("value"));
    }

    [Fact]
    public void LeadInGrace_AVenuesOwnIsWhatItSeesAgain()
        => Assert.Equal("5", Render(new Venue.VenueSettings { LeadInGraceSeconds = 5 }).Find(LeadInGrace).GetAttribute("value"));

    [Fact]
    public async Task LeadInGrace_WhatTheHostPicksReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(LeadInGrace).Change("10");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(10, saved?.Settings.LeadInGraceSeconds);
    }

    // --- Dynamic lead-ins ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DynamicLeadIns_AVenuesOwnIsWhatItSeesAgain(bool on)
        => Assert.Equal(on, Render(new Venue.VenueSettings { DynamicLeadIns = on }).Find(DynamicLeadIns).HasAttribute("checked"));

    [Fact]
    public async Task DynamicLeadIns_TurnedOnReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(DynamicLeadIns).Change(true);
        await cut.Find("form").SubmitAsync();

        Assert.True(saved?.Settings.DynamicLeadIns);
    }

    // --- Lead-in after a pause of ---

    [Fact]
    public void LeadInPause_OffersOneToFiveSeconds_AndANewVenueWaitsThree()
    {
        var cut = Render();

        Assert.Equal(["1 second", "2 seconds", "3 seconds", "4 seconds", "5 seconds"],
            cut.FindAll($"{LeadInPause} option").Select(o => o.TextContent.Trim()));
        Assert.Equal("3", cut.Find(LeadInPause).GetAttribute("value"));
    }

    [Fact]
    public void LeadInPause_AVenuesOwnIsWhatItSeesAgain()
        => Assert.Equal("2", Render(new Venue.VenueSettings { DynamicLeadInPauseSeconds = 2 }).Find(LeadInPause).GetAttribute("value"));

    [Fact]
    public async Task LeadInPause_WhatTheHostPicksReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(LeadInPause).Change("5");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(5, saved?.Settings.DynamicLeadInPauseSeconds);
    }

    // --- Show the offset on Now Playing ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShowOffset_AVenuesOwnIsWhatItSeesAgain(bool on)
        => Assert.Equal(on, Render(new Venue.VenueSettings { ShowLyricsOffsetControl = on }).Find(ShowOffset).HasAttribute("checked"));

    [Fact]
    public async Task ShowOffset_TurnedOnReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(ShowOffset).Change(true);
        await cut.Find("form").SubmitAsync();

        Assert.True(saved?.Settings.ShowLyricsOffsetControl);
    }

    /// <summary>Each sits in the Lyrics section, after the offset it shows (Show the offset) or after
    /// the existing rows (the lead-ins).</summary>
    [Theory]
    [InlineData(ShowOffset)]
    [InlineData(LeadInGrace)]
    [InlineData(DynamicLeadIns)]
    [InlineData(LeadInPause)]
    public void EachRow_SitsInTheLyricsSection(string selector)
    {
        var cut = Render();

        var section = cut.Find(selector).Closest("section")!;

        Assert.Contains(section.QuerySelectorAll("input, select"), control => control.Id == "venue-lyrics-offset");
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
