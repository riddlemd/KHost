using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Settings that are about the room rather than the computer, under General: when its
/// night ends, and how far its screen runs from its sound.</summary>
public class EditVenueDialogRoomTests : BunitContext
{
    private const string NightSelector = "select#venue-night-ends-at";

    public EditVenueDialogRoomTests()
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

    [Fact]
    public void NightEndsAt_OffersEveryHour_WithFourAmChosenForAVenueThatNeverChose()
    {
        var cut = Render(new Venue.VenueSettings());

        var options = cut.FindAll($"{NightSelector} option");

        Assert.Equal(24, options.Count);
        Assert.Equal("12:00 am", options[0].TextContent.Trim());
        Assert.Equal("12:00 pm", options[12].TextContent.Trim());
        Assert.Equal("11:00 pm", options[23].TextContent.Trim());
        Assert.Equal("240", cut.Find(NightSelector).GetAttribute("value"));
        Assert.Equal("4:00 am", options.Single(o => o.GetAttribute("value") == "240").TextContent.Trim());
    }

    [Fact]
    public void NightEndsAt_SaysWhatTonightCountsFrom()
    {
        var row = Render(new Venue.VenueSettings()).Find(NightSelector).Closest(".kh-venue-settings__row")!;
        var text = string.Join(' ', row.QuerySelector(".kh-note")!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("tips, songs sung tonight and the first-time boost", text);
    }

    [Fact]
    public void NightEndsAt_OpensOnWhatTheVenueHolds()
        => Assert.Equal("120", Render(new Venue.VenueSettings { NightEndsAt = new TimeOnly(2, 0) }).Find(NightSelector).GetAttribute("value"));

    [Fact]
    public async Task NightEndsAt_AChoiceMade_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(NightSelector).Change("360");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(new TimeOnly(6, 0), saved!.Settings.NightEndsAt);
    }

    /// <summary>A time between hours (carried from a hand-edited App Setting) is offered rather than
    /// shown blank, which a save would then move.</summary>
    [Fact]
    public void NightEndsAt_ATimeBetweenHours_IsShownRatherThanBlank()
    {
        var cut = Render(new Venue.VenueSettings { NightEndsAt = new TimeOnly(4, 30) });

        Assert.Equal("270", cut.Find(NightSelector).GetAttribute("value"));
        Assert.Contains(cut.FindAll($"{NightSelector} option"), o => o.TextContent.Trim() == "4:30 am");
    }

    private const string OffsetSelector = "input#venue-lyrics-offset";

    [Fact]
    public void LyricsOffset_IsNoneForAVenueThatNeverSetOne_AndSaysWhichWayIsLater()
    {
        var input = Render(new Venue.VenueSettings()).Find(OffsetSelector);

        Assert.Equal("0", input.GetAttribute("value"));
        Assert.Contains("Positive shows them later", input.Closest(".kh-venue-settings__row")!.QuerySelector(".kh-note")!.TextContent);
    }

    [Fact]
    public async Task LyricsOffset_Typed_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { LyricsOffsetMilliseconds = 40 }, venue => saved = venue);
        Assert.Equal("40", cut.Find(OffsetSelector).GetAttribute("value"));

        cut.Find(OffsetSelector).Change("-250");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(-250, saved!.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>Past two seconds either way is refused with the reason, not quietly pulled back.</summary>
    [Theory]
    [InlineData("2010")]
    [InlineData("-2010")]
    public async Task LyricsOffset_PastTheLimit_IsRefused(string typed)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(OffsetSelector).Change(typed);
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved);
        Assert.Contains("2000", cut.Find(OffsetSelector).Closest(".kh-venue-settings__row")!.ParentElement!.TextContent);
    }

    private const string StopFadeSelector = "select#venue-stop-fade";

    [Fact]
    public void StopFade_OffersTheFades_WithFiveSecondsChosenForAVenueThatNeverChose()
    {
        var cut = Render(new Venue.VenueSettings());

        var options = cut.FindAll($"{StopFadeSelector} option");

        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "8", "10", "15", "20", "30"], options.Select(o => o.GetAttribute("value")));
        Assert.Equal("No fade", options[0].TextContent.Trim());
        Assert.Equal("1 second", options[1].TextContent.Trim());
        Assert.Equal("30 seconds", options[^1].TextContent.Trim());
        Assert.Equal("5", cut.Find(StopFadeSelector).GetAttribute("value"));
        Assert.Contains("Stop fade", cut.Find(StopFadeSelector).Closest(".kh-venue-settings__row")!.TextContent);
    }

    [Fact]
    public void StopFade_OpensOnWhatTheVenueHolds()
        => Assert.Equal("8", Render(new Venue.VenueSettings { StopFadeSeconds = 8 }).Find(StopFadeSelector).GetAttribute("value"));

    /// <summary>A fade off the choices (carried from a hand-edited App Setting) opens as the nearest
    /// one rather than blank.</summary>
    [Fact]
    public void StopFade_AFadeOffTheChoices_OpensAsTheNearest()
        => Assert.Equal("8", Render(new Venue.VenueSettings { StopFadeSeconds = 7.2 }).Find(StopFadeSelector).GetAttribute("value"));

    [Fact]
    public async Task StopFade_AChoiceMade_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(StopFadeSelector).Change("10");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(10, saved!.Settings.StopFadeSeconds);
    }

    /// <summary>Five seconds is saved as unset, so the venue keeps following the default.</summary>
    [Fact]
    public async Task StopFade_FiveSecondsChosen_IsSavedAsUnset()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { StopFadeSeconds = 8 }, venue => saved = venue);

        cut.Find(StopFadeSelector).Change("5");
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.StopFadeSeconds);
    }

    private const string BackingSelector = "input#venue-default-backing-volume";

    /// <summary>Full for a venue that never chose, with its unit in the box, not the label.</summary>
    [Fact]
    public void DefaultBacking_IsFullForAVenueThatNeverChose_WithItsPercentInTheBox()
    {
        var input = Render(new Venue.VenueSettings()).Find(BackingSelector);
        var row = input.Closest(".kh-venue-settings__row")!;

        Assert.Equal("100", input.GetAttribute("value"));
        Assert.Equal("%", input.Closest(".kh-input-affix")!.QuerySelector(".kh-input-affix__text--suffix")!.TextContent);
        Assert.Contains("Default backing vocals volume", row.QuerySelector("label")!.TextContent);
        Assert.DoesNotContain("%", row.QuerySelector("label")!.TextContent);
    }

    [Fact]
    public async Task DefaultBacking_Typed_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { DefaultBackingVolume = 60 }, venue => saved = venue);
        Assert.Equal("60", cut.Find(BackingSelector).GetAttribute("value"));

        cut.Find(BackingSelector).Change("35");
        await cut.Find("form").SubmitAsync();

        Assert.Equal(35, saved!.Settings.DefaultBackingVolume);
    }

    /// <summary>Full is saved as unset, so the venue keeps following the default.</summary>
    [Fact]
    public async Task DefaultBacking_Full_IsSavedAsUnset()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { DefaultBackingVolume = 60 }, venue => saved = venue);

        cut.Find(BackingSelector).Change("100");
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.DefaultBackingVolume);
    }

    /// <summary>Past a fader's range is refused with the reason, not quietly pulled back.</summary>
    [Theory]
    [InlineData("140")]
    [InlineData("-5")]
    public async Task DefaultBacking_PastAFadersRange_IsRefused(string typed)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(BackingSelector).Change(typed);
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved);
        Assert.Contains("Between 0 and 100", cut.Find(BackingSelector).Closest(".kh-venue-settings__row")!.ParentElement!.TextContent);
    }

    private const string ColourBlindSelector = "input#venue-colour-blind-lyrics";

    /// <summary>Off for a venue that never chose, with the App Settings page's words.</summary>
    [Fact]
    public void ColourBlindLyrics_IsACheckbox_OffForAVenueThatNeverChose_SayingWhatItDoes()
    {
        var box = Render(new Venue.VenueSettings()).Find(ColourBlindSelector);
        var row = box.Closest(".kh-venue-settings__row")!;

        Assert.Equal("checkbox", box.GetAttribute("type"));
        Assert.False(box.HasAttribute("checked"));
        Assert.Contains("Colour-blind friendly lyrics", row.TextContent);
        Assert.Contains("easier to tell apart for colour-blind viewers", string.Join(' ', row.QuerySelector(".kh-note")!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColourBlindLyrics_Flipped_ReachesTheSavedVenue(bool was)
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { ColorBlindFriendlyLyrics = was }, venue => saved = venue);
        Assert.Equal(was, cut.Find(ColourBlindSelector).HasAttribute("checked"));

        cut.Find(ColourBlindSelector).Change(!was);
        await cut.Find("form").SubmitAsync();

        Assert.Equal(!was, saved!.Settings.ColorBlindFriendlyLyrics);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
