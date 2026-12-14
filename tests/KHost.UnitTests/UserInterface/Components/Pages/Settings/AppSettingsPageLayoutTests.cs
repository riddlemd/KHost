using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>TODO 68: the page became a full-width, multi-column grid of per-section panels
/// instead of one narrow card. These pin the grid itself, so a merge of two sections back into
/// one panel or a dropped grid container goes red rather than silently reverting the layout.</summary>
public class AppSettingsPageLayoutTests : BunitContext
{
    // Every element id the pre-grid markup carried, gathered from the other AppSettingsPage test
    // fixtures: a rework that drops one still compiles and still saves, so nothing else catches it.
    private static readonly string[] ExpectedIds =
    [
        "launch-screen-on-startup",
        "graphics-scale",
        "dynamic-lead-ins",
        "dynamic-lead-in-pause",
        "lead-in-grace",
    ];

    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageLayoutTests()
    {
        this.AddKHostTestDefaults();

        Services.AddNewVenuesSection();

        _settings.Current.Returns(_ => _stored with { });
        _settings.DefaultMediaDirectory.Returns("/karaoke");
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(new AppSettingsSaveResult(true));

        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddBreakMusicSection();
    }

    /// <summary>Framed like every other settings page: one card titled with its glyph, the
    /// section panels and the Save button inside it.</summary>
    [Fact]
    public void Render_ThePage_IsOneTitledCardHoldingThePanelsAndSave()
    {
        var page = Render<AppSettingsPage>();

        var card = page.Find(".kh-settings-page > .kh-card.kh-app-settings");
        var title = card.QuerySelector(":scope > .kh-card__header .kh-card__title")!;
        Assert.Equal("App Settings", title.TextContent.Trim());
        Assert.NotNull(title.QuerySelector(".bi-gear-fill"));

        var body = card.QuerySelector(":scope > .kh-card__body")!;
        Assert.NotNull(body.QuerySelector(":scope > .kh-app-settings__grid"));
        Assert.NotNull(body.QuerySelector(":scope > .kh-app-settings__actions button"));
    }

    [Fact]
    public void Render_EachSection_IsItsOwnPanelInsideOneGridContainer()
    {
        var page = Render<AppSettingsPage>();

        var grid = page.Find(".kh-app-settings__grid");
        var panels = grid.QuerySelectorAll(":scope > .kh-app-settings__panel");

        // Interface, Screens, Updates, Playback, Lyrics, Break music, New venues, Ads, Pagination, Media, FFmpeg, Video, Beta: one panel each, not folded
        // two-to-a-card, and every one is a direct child of the grid so the CSS grid actually
        // lays them out rather than a wrapper it never sees.
        Assert.Equal(13, panels.Length);
        Assert.All(panels, panel => Assert.Contains("kh-card", panel.ClassList));

        var titles = panels
            .Select(panel => panel.QuerySelector(".kh-card__title")?.TextContent.Trim())
            .ToList();
        Assert.Equal(
            ["Interface", "Screens", "Updates", "Playback", "Lyrics", "Break music", "New venues", "Ads", "Pagination", "Media", "FFmpeg", "Video", "Beta"],
            titles);
    }

    /// <summary>Closing a dialog by clicking outside it applies to every dialog, so it sits in Interface,
    /// not under one area of the console.</summary>
    [Fact]
    public void CloseDialogsOnOutsideClick_SitsInTheInterfacePanel()
    {
        var page = Render<AppSettingsPage>();

        var panel = page.Find("input#close-dialogs-outside-click").Closest(".kh-app-settings__panel")!;

        Assert.Equal("Interface", panel.QuerySelector(".kh-card__title")!.TextContent.Trim());
    }

    /// <summary>Every lyric setting reaches timed lyrics alone, so the panel says so once, above its
    /// rows, rather than in each row's note.</summary>
    [Fact]
    public void Lyrics_SaysOnceAboveItsRows_ThatOnlyTimedLyricsAreAffected()
    {
        var page = Render<AppSettingsPage>();
        var lyrics = page.FindAll(".kh-app-settings__panel").Single(p => p.QuerySelector(".kh-card__title")!.TextContent.Trim() == "Lyrics");
        var body = lyrics.QuerySelector(".kh-card__body")!;

        Assert.Contains("timed lyrics", body.FirstElementChild!.TextContent);
        Assert.Contains("kh-app-settings__intro", body.FirstElementChild.ClassList);
        var notes = body.QuerySelectorAll(".kh-app-settings__description .kh-note");
        Assert.NotEmpty(notes);
        Assert.All(notes, note => Assert.DoesNotContain("CD+G", note.TextContent));
    }

    /// <summary>Settings that moved to the venue (Edit Venue) are no longer rows here.</summary>
    [Theory]
    [InlineData("stop-fade")]
    [InlineData("backing-vocal-volume")]
    [InlineData("colour-blind-lyrics")]
    [InlineData("estimated-wait-rounding")]
    [InlineData("estimated-wait-gap")]
    [InlineData("default-search-mode")]
    public void MovedToTheVenue_HasNoRowHere(string id)
        => Assert.Empty(Render<AppSettingsPage>().FindAll($"#{id}"));

    /// <summary>The same, for a moved row the page drew with no id of its own.</summary>
    [Theory]
    [InlineData("Song controls")]
    public void MovedToTheVenue_HasNoRowLabelledHere(string label)
        => Assert.DoesNotContain(label, Render<AppSettingsPage>().FindAll(".kh-app-settings__labelled, .kh-app-settings__row > .kh-form-check-label")
            .Select(row => row.ChildNodes.First(node => node.TextContent.Trim().Length > 0).TextContent.Trim()));

    /// <summary>The label names the setting; what blank means is the note's job.</summary>
    [Fact]
    public void MediaDirectory_SaysWhatBlankMeansUnderTheRow_NotInTheLabel()
    {
        var page = Render<AppSettingsPage>();
        var row = page.Find("input#media-directory").Closest(".kh-app-settings__row")!;

        Assert.DoesNotContain("blank", row.QuerySelector(".kh-app-settings__labelled")!.TextContent);
        Assert.Contains("/karaoke", row.NextElementSibling!.QuerySelector(".kh-note")!.TextContent);
    }

    [Fact]
    public void Render_EveryPreviouslyPresentFieldId_IsStillInTheGrid()
    {
        var page = Render<AppSettingsPage>();

        var grid = page.Find(".kh-app-settings__grid");

        foreach (var id in ExpectedIds)
            Assert.NotNull(grid.QuerySelector($"#{id}"));
    }
    /// <summary>The settings search sits in the page card's header, right of the title, above every panel.</summary>
    [Fact]
    public void TheSearch_SitsInThePageHeader()
    {
        var header = Render<AppSettingsPage>().Find(".kh-app-settings > .kh-card__header");

        Assert.NotNull(header.QuerySelector(".kh-card__title + .kh-settings-search input[type=search]"));
    }
}
