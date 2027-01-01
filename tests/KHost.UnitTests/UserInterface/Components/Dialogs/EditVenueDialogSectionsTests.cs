using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's areas down the left, one shown at a time with its sections open; a
/// refused save shows the area holding the reason.</summary>
public class EditVenueDialogSectionsTests : BunitContext
{
    private static readonly string[] AreaTitles = ["Venue", "Screen", "Songs & music", "Queue & singers", "Hosting dashboard"];

    /// <summary>Each area's titled sections, top to bottom. Venue and Hosting dashboard are one
    /// untitled run of rows each.</summary>
    public static TheoryData<string, string[]> AreaSections() => new()
    {
        { "Venue", [] },
        { "Screen", ["Theme", "Colors", "Layout", "Backgrounds", "Logos", "Marquee", "Lyric progress", "QR codes", "“Up next” card"] },
        { "Songs & music", ["Playback", "Lyrics", "Word filter", "Break music", "Ads"] },
        { "Queue & singers", ["Rotation", "Limits", "Duplicate songs", "Showing the queue", "Singers & guests"] },
        { "Hosting dashboard", [] },
    };

    public EditVenueDialogSectionsTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();
        var breakMusic = Substitute.For<IBreakMusicService>();
        // The host's own playlists active, so the section shows the playlist row it orders.
        var library = Substitute.For<IBreakMusicProvider>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider> { library });
        breakMusic.LibraryProvider.Returns(library);
        breakMusic.ActiveProvider.Returns(library);
        var visualizations = Substitute.For<IVisualisationPlaylistService>();
        visualizations.ListsPlaylists();
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualizations);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(plugins);
    }

    [Fact]
    public void Opening_ListsTheAreasDownTheLeft_AndShowsTheVenueFirst()
    {
        var cut = Render();

        Assert.Equal(AreaTitles, cut.FindAll(AreaButton).Select(b => b.TextContent.Trim()));
        Assert.Equal(["venue"], cut.FindAll(".kh-venue-area--active").Select(a => a.GetAttribute("data-area")));
        Assert.Equal("true", cut.Find($"{AreaButton}[data-area='venue']").GetAttribute("aria-current"));
    }

    /// <summary>The name is what a host opens the dialog for: it is in the area the dialog opens on.</summary>
    [Fact]
    public void Opening_PutsTheNameInTheVenueArea()
        => Assert.Equal("venue", Render().Find(".kh-venue-settings__section--head input").Closest(".kh-venue-area")!.GetAttribute("data-area"));

    [Theory]
    [MemberData(nameof(AreaSections))]
    public void EachArea_HoldsItsSectionsInOrder(string area, string[] sections)
        => Assert.Equal(sections, Area(Render(), area).QuerySelectorAll(".kh-venue-settings__section-title").Select(TitleText));

    /// <summary>The jumps listed under an area are the sections it draws: a section removed from the
    /// dialog must leave the list too, or its jump goes nowhere (the old "Closing" did).</summary>
    [Theory]
    [MemberData(nameof(AreaSections))]
    public void EachArea_ListsTheJumpsToTheSectionsItDraws(string area, string[] sections)
        => Assert.Equal(sections, EditVenueDialog.Areas.Single(a => a.Title == area).Sections);

    /// <summary>Every area holds something, and nothing sits outside one.</summary>
    [Fact]
    public void EverySection_IsInAnArea()
    {
        var cut = Render();

        Assert.All(cut.FindAll(".kh-venue-settings__section"), section => Assert.NotNull(section.Closest(".kh-venue-area")));
        Assert.Equal(AreaTitles.Length, cut.FindAll(".kh-venue-area").Count);
    }

    [Fact]
    public void ClickingAnArea_ShowsItAlone_FromItsTop()
    {
        var cut = Render();

        cut.Find($"{AreaButton}[data-area='queue']").Click();

        Assert.Equal(["queue"], cut.FindAll(".kh-venue-area--active").Select(a => a.GetAttribute("data-area")));
        Assert.Null(cut.Find($"{AreaButton}[data-area='venue']").GetAttribute("aria-current"));
        // settings-search.js lands it (from the top, or at its matches while searching).
        var landing = JSInterop.VerifyInvoke("KHostSettingsSearch.showArea").Arguments;
        Assert.Equal(".kh-venue-edit-dialog__pane", landing[0]);
        Assert.Equal("queue", cut.Find(landing[1]!.ToString()!).GetAttribute("data-area"));
    }

    /// <summary>Under the area shown, its sections: one click to any of them.</summary>
    [Fact]
    public void TheAreaShown_ListsItsSections_EachAJump()
    {
        var cut = Render();
        cut.Find($"{AreaButton}[data-area='screen']").Click();

        var jumps = cut.FindAll(".kh-venue-edit-dialog__jump");
        Assert.Equal(["Theme", "Colors", "Layout", "Backgrounds", "Logos", "Marquee", "Lyric progress", "QR codes", "“Up next” card"],
            jumps.Select(j => j.TextContent.Trim()));

        jumps.Single(j => j.TextContent.Trim() == "Marquee").Click();
        var target = JSInterop.VerifyInvoke("KHostSettingsSearch.jumpTo").Arguments.Single()!.ToString()!;
        Assert.Equal("Marquee", TitleText(cut.Find(target).QuerySelector(".kh-venue-settings__section-title")!));
    }

    /// <summary>An area of one untitled run of rows has nothing to jump to.</summary>
    [Fact]
    public void AnAreaWithoutSections_ListsNoJumps()
        => Assert.Empty(Render().FindAll(".kh-venue-edit-dialog__jump"));

    [Fact]
    public void EverySection_HasItsOwnId()
    {
        var ids = Render().FindAll(".kh-venue-settings__section").Select(s => s.Id).ToList();

        Assert.All(ids, id => Assert.False(string.IsNullOrEmpty(id)));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    /// <summary>The fixed control column and one-line notes hang off this modifier, which the
    /// shared row styles of the wizard and the other dialogs do not carry.</summary>
    [Fact]
    public void Opening_LaysTheRowsOutInColumns()
        => Assert.Contains("kh-venue-settings--columns", Render().Find("form.kh-venue-settings").ClassList);

    /// <summary>Within a section: what a switch reveals sits right under it, a switch that gates the
    /// whole section leads it, and otherwise the fields come before the switches.</summary>
    [Theory]
    [MemberData(nameof(SectionRowOrders))]
    public void Opening_LaysEachSectionsRowsOutInOrder(string section, string[] rows)
    {
        var cut = Render(new Venue
        {
            Name = "The Lounge",
            Settings = { MarqueeEnabled = true, BreakMusicCardEnabled = true, WarnOnDuplicateSong = true, LyricWordFilterEnabled = true, IdleScreen = IdleScreen.Visualization },
        });

        Assert.Equal(rows, RowLabels(cut, section));
    }

    /// <summary>Keyed by section title, or by area for an area that is one untitled run of rows.</summary>
    public static TheoryData<string, string[]> SectionRowOrders() => new()
    {
        { "Venue", ["Night ends at", "Notes"] },
        { "Backgrounds", ["Placeholder image", "Visualization playlist", "CD+G songs", "While nothing plays", "Idle visualization playlist"] },
        { "Logos", ["Venue logo", "Host logo"] },
        {
            "Marquee",
            [
                "Message", "Entry format", "Entry format (no song)", "Singers to show",
                "Text size", "Scroll speed", "Divider", "Hold “Up next” at the edge instead of scrolling it",
                "Show the line once per pass instead of repeating it",
            ]
        },
        { "Playback", ["Stop fade", "Stop after the last lyric", "Default backing vocals volume"] },
        { "Lyrics", ["Lyrics offset", "Show the offset on Now Playing", "Color-blind friendly lyrics", "Lead-in grace", "Enable dynamic lead-ins", "Lead-in after a pause of"] },
        { "Word filter", ["Replace words in the lyrics", "Words to replace"] },
        { "“Up next” card", ["Preview over", "Auto announce next singer", "Behind the card", "Presets", "Panel opacity", "Panel blur", "Panel edge", "Word edge", "Small lines", "Name size"] },
        { "Break music", ["Break music playlist", "During a singer's song", "Fade", "Singer break crossfade"] },
        { "Ads", ["Ad playlist"] },
        { "Rotation", ["Edit singer queue rotation strategy", "What Skip does"] },
        { "Limits", ["Songs a singer may have queued", "Refuse a song another singer already has queued", "Remove singers with no songs after", "Show the time left in the singer queue"] },
        { "Duplicate songs", ["Warn when queueing a song already queued or recently sung", "Consider a song recently sung within"] },
        { "Showing the queue", ["Show estimated wait time in the singer queue", "Estimate rounding", "Singer changeover modifier"] },
        { "Singers & guests", ["Allow singer aliases", "Track tips for singers", "Show guests on their phones what is queued"] },
        { "Hosting dashboard", ["Song controls", "Default search mode", "Show the Preview panel"] },
    };

    /// <summary>A reason in an area not shown would leave Save looking as if it did nothing.</summary>
    [Fact]
    public void Saving_Refused_ShowsTheAreaHoldingTheReason()
    {
        var cut = Render(new Venue { Name = "" });

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("showVenueErrors"));
    }

    /// <summary>Enter in a field submits the form itself rather than pressing Save.</summary>
    [Fact]
    public void SubmittingTheForm_Refused_ShowsTheAreaHoldingTheReason()
    {
        var cut = Render(new Venue { Name = "" });

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("showVenueErrors"));
    }

    /// <summary>A refused field must say why under itself, or the area shown holds nothing and Save
    /// still looks dead. These had no message until a refused song limit showed the gap.</summary>
    [Theory]
    [InlineData("Limits", "#venue-remote-song-limit")]
    [InlineData("Marquee", "#marquee-singer-count")]
    public void Saving_AFieldOutOfRange_SaysWhyInsideItsSection(string section, string field)
    {
        var cut = Render(new Venue
        {
            Name = "The Lounge",
            Settings = { RemoteSongLimit = 150, MarqueeEnabled = true, MarqueeSingerCount = 50 },
        });

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        var titled = Section(cut, section);
        Assert.NotNull(titled.QuerySelector(field));
        Assert.NotEmpty(titled.QuerySelectorAll(".validation-message"));
    }

    [Fact]
    public void Saving_Accepted_ShowsNoArea()
    {
        Venue? saved = null;
        var cut = Render(new Venue { Name = "The Lounge" }, venue => saved = venue);

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        cut.WaitForAssertion(() => Assert.NotNull(saved));
        JSInterop.VerifyNotInvoke("showVenueErrors");
    }

    private const string AreaButton = ".kh-venue-edit-dialog__area-btn";

    private static AngleSharp.Dom.IElement Area(IRenderedComponent<EditVenueDialog> cut, string title)
        => cut.FindAll(".kh-venue-area").Single(a => a.QuerySelector(".kh-venue-area__title")!.TextContent.Trim() == title);

    private static AngleSharp.Dom.IElement Section(IRenderedComponent<EditVenueDialog> cut, string title)
        => cut.FindAll(".kh-venue-settings__section")
            .Single(s => s.QuerySelector(".kh-venue-settings__section-title") is { } t && TitleText(t) == title);

    /// <summary>A title's own words, not a host's tag or count beside them.</summary>
    private static string TitleText(AngleSharp.Dom.IElement title)
        => title.ChildNodes.Where(n => n.NodeType == AngleSharp.Dom.NodeType.Text)
            .Select(n => n.TextContent.Trim()).FirstOrDefault(t => t.Length > 0) ?? "";

    /// <summary>Each row's label as the host reads it, top to bottom, inside one section (or one
    /// area's untitled rows): the label's own words, not the note nested under them.</summary>
    private static List<string> RowLabels(IRenderedComponent<EditVenueDialog> cut, string key)
    {
        var titled = cut.FindAll(".kh-venue-settings__section")
            .SingleOrDefault(s => s.QuerySelector(".kh-venue-settings__section-title") is { } t && TitleText(t) == key);
        var scope = titled ?? Area(cut, key);

        // The venue's name and Enabled box lead the Venue area outside any section: not settings rows.
        return scope.QuerySelectorAll(".kh-venue-settings__row, .kh-venue-settings__field, .kh-venue-queue-behavior__rotation-row")
            .Where(row => row.Closest(".kh-venue-settings__section") is not null)
            .Select(row => row.QuerySelector(".kh-form-label, .kh-form-check-label, button")!)
            .Select(label => label.ChildNodes
                .Where(node => node.NodeType == AngleSharp.Dom.NodeType.Text)
                .Select(node => node.TextContent.Trim())
                .FirstOrDefault(text => text.Length > 0) ?? label.TextContent.Trim())
            .ToList();
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue? venue = null, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps =>
        {
            ps.Add(p => p.IsOpen, true)
              .Add(p => p.Venue, venue ?? new Venue { Name = "The Lounge" });

            if (onSave is not null)
                ps.Add(p => p.OnSave, onSave);
        });
}
