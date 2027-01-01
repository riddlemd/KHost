using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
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

        var visualizations = Substitute.For<IVisualisationPlaylistService>();
        visualizations.ListsPlaylists();
        Services.AddSingleton(visualizations);

        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);

        // Built ahead of Returns(): configuring a provider substitute inside that call's argument
        // list would consume the "last call" Returns() needs for Providers itself.
        IReadOnlyList<IMediaProvider> providers = [Provider(SearchModes.Local, "Local"), Provider("ExampleMediaProvider", "Example")];
        var search = Substitute.For<IMediaSearchService>();
        search.Providers.Returns(providers);
        Services.AddSingleton(search);
    }

    private static IMediaProvider Provider(string sourceName, string displayName)
    {
        var provider = Substitute.For<IMediaProvider>();
        provider.SourceName.Returns(sourceName);
        provider.DisplayName.Returns(displayName);
        return provider;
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

    // --- Preview panel ---

    private const string PreviewSelector = "input#venue-show-preview-panel";

    [Fact]
    public void PreviewPanel_OnForAVenueThatNeverChose_WarnsItDrawsTheScreenTwice()
    {
        // Given a venue that never chose
        // When Edit Venue opens
        var cut = Render(new Venue.VenueSettings());

        // Then the switch is on, and its note says it draws the screen again
        Assert.True(cut.Find(PreviewSelector).HasAttribute("checked"));
        Assert.Contains("drawn a second time", cut.Find(PreviewSelector).Closest("label")!.TextContent);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task PreviewPanel_Changed_ReachesTheSavedVenue(bool was, bool now)
    {
        // Given a venue with the panel on or off
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { ShowPreviewPanel = was }, venue => saved = venue);

        // When the switch flips and the venue is saved
        cut.Find(PreviewSelector).Change(now);
        await cut.Find("form").SubmitAsync();

        // Then the saved venue has the new choice
        Assert.Equal(now, saved!.Settings.ShowPreviewPanel);
    }

    // --- Estimate rounding (Queue behavior, beside the estimated wait it rounds) ---

    private const string RoundingSelector = "select#venue-estimated-wait-rounding";

    /// <summary>Off for a venue that never chose, with the App Settings page's choices and words,
    /// right under the switch that shows the wait.</summary>
    [Fact]
    public void EstimateRounding_OffersEveryChoice_OffForAVenueThatNeverChose_UnderTheWaitSwitch()
    {
        var cut = Render(new Venue.VenueSettings());

        var select = cut.Find(RoundingSelector);
        var row = select.Closest(".kh-venue-settings__row")!;

        Assert.Equal(EstimatedWaitDisplay.Choices.Select(EstimatedWaitDisplay.Label), cut.FindAll($"{RoundingSelector} option").Select(o => o.TextContent.Trim()));
        Assert.Equal(nameof(EstimatedWaitRounding.Off), select.GetAttribute("value"));
        Assert.Contains("Estimate rounding", row.TextContent);
        Assert.Contains("Rounding is always up", Squash(row.QuerySelector(".kh-note")!.TextContent));
        Assert.Contains("Show estimated wait time", row.PreviousElementSibling!.TextContent);
    }

    [Theory]
    [InlineData(EstimatedWaitRounding.Off, EstimatedWaitRounding.FiveMinutes)]
    [InlineData(EstimatedWaitRounding.Rough, EstimatedWaitRounding.Off)]
    public async Task EstimateRounding_Changed_ReachesTheSavedVenue(EstimatedWaitRounding was, EstimatedWaitRounding now)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { EstimatedWaitRounding = was }, venue => saved = venue);
        Assert.Equal(was.ToString(), cut.Find(RoundingSelector).GetAttribute("value"));

        cut.Find(RoundingSelector).Change(now.ToString());
        await cut.Find("form").SubmitAsync();

        Assert.Equal(now, saved!.Settings.EstimatedWaitRounding);
    }

    // --- Singer changeover modifier (Queue behavior, under the rounding it is applied before) ---

    private const string ChangeoverSelector = "select#venue-estimated-wait-gap";

    [Fact]
    public void Changeover_OffersEveryChoice_OffForAVenueThatNeverChose_UnderTheRounding()
    {
        var cut = Render(new Venue.VenueSettings());

        var select = cut.Find(ChangeoverSelector);
        var row = select.Closest(".kh-venue-settings__row")!;

        Assert.Equal(EstimatedWaitGap.Choices.Select(EstimatedWaitGap.Label), cut.FindAll($"{ChangeoverSelector} option").Select(o => o.TextContent.Trim()));
        Assert.Equal("0", select.GetAttribute("value"));
        Assert.Contains("Singer changeover modifier", row.TextContent);
        Assert.Contains("Applied before Estimate rounding", Squash(row.QuerySelector(".kh-note")!.TextContent));
        Assert.Contains("Estimate rounding", row.PreviousElementSibling!.TextContent);
    }

    [Theory]
    [InlineData(0, 90)]
    [InlineData(300, 0)]
    public async Task Changeover_Changed_ReachesTheSavedVenue(int was, int now)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { EstimatedWaitGapSeconds = was }, venue => saved = venue);
        Assert.Equal(was.ToString(System.Globalization.CultureInfo.InvariantCulture), cut.Find(ChangeoverSelector).GetAttribute("value"));

        cut.Find(ChangeoverSelector).Change(now.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await cut.Find("form").SubmitAsync();

        Assert.Equal(now, saved!.Settings.EstimatedWaitGapSeconds);
    }

    // --- Default search mode (Hosting Dashboard, under song controls) ---

    private const string SearchModeSelector = "select#venue-default-search-mode";

    /// <summary>"Remember" first, then every mode Song Search offers, Local included, as App Settings
    /// listed them; Local for a venue that never chose.</summary>
    [Fact]
    public void DefaultSearchMode_ListsRememberThenEveryLoadedMode_LocalForAVenueThatNeverChose()
    {
        var cut = Render(new Venue.VenueSettings());

        var options = cut.FindAll($"{SearchModeSelector} option");
        var row = cut.Find(SearchModeSelector).Closest(".kh-venue-settings__row")!;

        Assert.Equal([SearchModes.Remember, SearchModes.Local, "ExampleMediaProvider"], options.Select(o => o.GetAttribute("value")));
        Assert.Equal(["Remember the last one used", "Local", "Example"], options.Select(o => o.TextContent.Trim()));
        Assert.Equal(SearchModes.Local, cut.Find(SearchModeSelector).GetAttribute("value"));
        Assert.Contains("What Song Search starts in", Squash(row.QuerySelector(".kh-note")!.TextContent));
        Assert.Contains("Song controls", row.PreviousElementSibling!.TextContent);
    }

    /// <summary>Local is what a venue that never chose starts in, so it is saved as unset.</summary>
    [Theory]
    [InlineData(null, "ExampleMediaProvider", "ExampleMediaProvider")]
    [InlineData(null, SearchModes.Remember, SearchModes.Remember)]
    [InlineData("ExampleMediaProvider", SearchModes.Local, null)]
    public async Task DefaultSearchMode_Changed_ReachesTheSavedVenue(string? was, string now, string? stored)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { DefaultSearchMode = was }, venue => saved = venue);

        cut.Find(SearchModeSelector).Change(now);
        await cut.Find("form").SubmitAsync();

        Assert.Equal(stored, saved!.Settings.DefaultSearchMode);
    }

    private static string Squash(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
