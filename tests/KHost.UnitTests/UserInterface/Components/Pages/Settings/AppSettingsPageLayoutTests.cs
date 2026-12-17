using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The page's panels sit in areas down the left, one shown at a time, as Edit Venue's
/// sections do. These pin the areas and the panels in each, so a panel moved, merged or dropped
/// goes red rather than silently changing the page.</summary>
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
        Assert.NotNull(body.QuerySelector(":scope > .kh-app-settings__shell .kh-app-settings__grid"));
        Assert.NotNull(body.QuerySelector(":scope > .kh-app-settings__actions button"));
    }

    private const string AreaButton = ".kh-app-settings__area-btn";

    [Fact]
    public void Render_ListsTheAreasDownTheLeft_AndShowsConsoleFirst()
    {
        var page = Render<AppSettingsPage>();

        Assert.Equal(["Console", "Screen & playback", "Media & system", "Beta"],
            page.FindAll(AreaButton).Select(b => b.TextContent.Trim()));
        Assert.Equal(["console"], page.FindAll(".kh-app-settings__area--active").Select(a => a.GetAttribute("data-area")));
        Assert.Equal("true", page.Find($"{AreaButton}[data-area='console']").GetAttribute("aria-current"));
    }

    public static TheoryData<string, string[]> AreaPanels() => new()
    {
        { "console", ["Interface", "Lyrics", "Pagination"] },
        { "playback", ["Screens", "Video", "Break music", "Ads"] },
        { "system", ["Media", "FFmpeg", "Updates"] },
        { "beta", ["Beta"] },
    };

    /// <summary>Each section is still its own panel (a card), in its area, in this order.</summary>
    [Theory]
    [MemberData(nameof(AreaPanels))]
    public void Render_EachArea_HoldsItsPanelsInOrder(string area, string[] panels)
    {
        var page = Render<AppSettingsPage>();

        var shown = page.Find($".kh-app-settings__area[data-area='{area}']").QuerySelectorAll(".kh-app-settings__panel");
        Assert.All(shown, panel => Assert.Contains("kh-card", panel.ClassList));
        Assert.Equal(panels, shown.Select(panel => panel.QuerySelector(".kh-card__title")!.TextContent.Trim()));
    }

    [Fact]
    public void Render_EveryPanel_IsInAnArea()
    {
        var page = Render<AppSettingsPage>();

        Assert.Equal(11, page.FindAll(".kh-app-settings__panel").Count);
        Assert.All(page.FindAll(".kh-app-settings__panel"), panel => Assert.NotNull(panel.Closest(".kh-app-settings__area")));
    }

    /// <summary>New venues went with venue cloning: a venue added starts on the built-in defaults,
    /// so the page has no area, panel or control for them.</summary>
    [Fact]
    public void Render_HasNothingLeftOfNewVenues()
    {
        var page = Render<AppSettingsPage>();

        Assert.DoesNotContain("New venues", page.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(page.FindAll("[data-area='venues']"));
        Assert.Empty(page.FindAll("[id^='new-venue-'], [id^='app-settings-panel-new-venues']"));
        Assert.Empty(page.FindAll(".kh-placeholder-image"));
    }

    [Fact]
    public void ClickingAnArea_ShowsItAlone_FromItsTop()
    {
        var page = Render<AppSettingsPage>();

        page.Find($"{AreaButton}[data-area='system']").Click();

        Assert.Equal(["system"], page.FindAll(".kh-app-settings__area--active").Select(a => a.GetAttribute("data-area")));
        Assert.Null(page.Find($"{AreaButton}[data-area='console']").GetAttribute("aria-current"));
        // settings-search.js lands it (from the top, or at its matches while searching).
        var landing = JSInterop.VerifyInvoke("KHostSettingsSearch.showArea").Arguments;
        Assert.Equal(".kh-shell", landing[0]);
        Assert.Equal("system", page.Find(landing[1]!.ToString()!).GetAttribute("data-area"));
    }

    /// <summary>Under the area shown, its panels, each a jump; one-panel areas list none.</summary>
    [Fact]
    public void TheAreaShown_ListsItsPanels_EachAJump()
    {
        var page = Render<AppSettingsPage>();
        page.Find($"{AreaButton}[data-area='playback']").Click();

        var jumps = page.FindAll(".kh-app-settings__jump");
        Assert.Equal(["Screens", "Video", "Break music", "Ads"], jumps.Select(j => j.TextContent.Trim()));

        jumps.Single(j => j.TextContent.Trim() == "Break music").Click();
        var target = JSInterop.VerifyInvoke("KHostSettingsSearch.jumpTo").Arguments.Single()!.ToString()!;
        Assert.Equal("Break music", page.Find(target).QuerySelector(".kh-card__title")!.TextContent.Trim());

        page.Find($"{AreaButton}[data-area='beta']").Click();
        Assert.Empty(page.FindAll(".kh-app-settings__jump"));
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
    [InlineData("color-blind-lyrics")]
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
