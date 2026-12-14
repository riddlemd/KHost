using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The venue dialog opens with every titled section folded, and a refused save unfolds
/// the ones holding the reason.</summary>
public class EditVenueDialogSectionsTests : BunitContext
{
    private static readonly string[] SectionTitles =
    [
        "General", "Theme", "Screen colours", "Screen layout", "Screen marquee", "Lyric progress", "Screen QR codes", "“Up next” card", "Visualisations", "Break music", "Ads", "Queue behavior",
        "Hosting Dashboard", "Guests on their phones", "Tipping", "Notes",
    ];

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
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualisations);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(plugins);
    }

    [Fact]
    public void Opening_FoldsEveryTitledSection()
    {
        var sections = Render().FindAll("details.kh-venue-settings__section");

        Assert.Equal(SectionTitles, sections.Select(s => s.QuerySelector("summary")!.TextContent.Trim()));
        Assert.All(sections, section => Assert.False(section.HasAttribute("open"), section.TextContent));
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
            Settings = { MarqueeEnabled = true, BreakMusicCardEnabled = true, WarnOnDuplicateSong = true },
        });

        Assert.Equal(rows, RowLabels(cut, section));
    }

    public static TheoryData<string, string[]> SectionRowOrders() => new()
    {
        {
            "Screen marquee",
            [
                "Message", "Entry format", "Singers to show",
                "Text size", "Scroll speed", "Divider", "Hold “Up next” at the edge instead of scrolling it",
            ]
        },
        { "General", ["Placeholder image", "Night ends at", "Stop fade", "Stop after the last lyric", "Default backing vocals volume", "Lyrics offset", "Colour-blind friendly lyrics"] },
        { "“Up next” card", ["Preview over", "Put who is up on the screens by itself", "Behind the card", "Presets", "Panel opacity", "Panel blur", "Panel edge", "Word edge", "Small lines", "Name size"] },
        { "Break music", ["Break music playlist", "During a singer's song", "Fade", "Singer break crossfade"] },
        { "Ads", ["Ad playlist"] },
        {
            "Queue behavior",
            [
                "Edit Singer Queue Rotation Strategy",
                "Songs a singer may have queued", "Refuse a song another singer already has queued",
                "Remove singers with no songs after",
                "Warn when queueing a song already queued or recently sung", "Consider a song recently sung within",
                "Show estimated wait time in the singer queue", "Estimate rounding", "Singer changeover modifier",
                "Allow Singer Aliases",
                "Clear queue when closing",
                "Clear queued songs when closing",
                "Remove singers who never sang",
            ]
        },
        { "Hosting Dashboard", ["Song controls", "Default search mode"] },
    };

    /// <summary>The name is what a host opens the dialog for, so it is never behind a fold.</summary>
    [Fact]
    public void Opening_LeavesTheNameOutsideAnyFold()
    {
        var name = Render().Find(".kh-venue-settings__section--head input");

        Assert.Null(name.Closest("details"));
    }

    /// <summary>A reason inside a folded section would leave Save looking as if it did nothing.</summary>
    [Fact]
    public void Saving_Refused_UnfoldsTheSectionsHoldingTheReason()
    {
        var cut = Render(new Venue { Name = "" });

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("openSectionsWithErrors"));
    }

    /// <summary>Enter in a field submits the form itself rather than pressing Save.</summary>
    [Fact]
    public void SubmittingTheForm_Refused_UnfoldsTheSectionsHoldingTheReason()
    {
        var cut = Render(new Venue { Name = "" });

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("openSectionsWithErrors"));
    }

    /// <summary>A refused field must say why under itself, or the unfolded section shows nothing and
    /// Save still looks dead. These had no message until a refused song limit showed the gap.</summary>
    [Theory]
    [InlineData("Queue behavior", "#venue-remote-song-limit")]
    [InlineData("Screen marquee", "#marquee-singer-count")]
    public void Saving_AFieldOutOfRange_SaysWhyInsideItsSection(string section, string field)
    {
        var cut = Render(new Venue
        {
            Name = "The Lounge",
            Settings = { RemoteSongLimit = 150, MarqueeEnabled = true, MarqueeSingerCount = 50 },
        });

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        var fold = cut.FindAll("details.kh-venue-settings__section")
            .Single(d => d.QuerySelector("summary")!.TextContent.Trim() == section);
        Assert.NotNull(fold.QuerySelector(field));
        Assert.NotEmpty(fold.QuerySelectorAll(".validation-message"));
    }

    [Fact]
    public void Saving_Accepted_UnfoldsNothing()
    {
        Venue? saved = null;
        var cut = Render(new Venue { Name = "The Lounge" }, venue => saved = venue);

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        cut.WaitForAssertion(() => Assert.NotNull(saved));
        JSInterop.VerifyNotInvoke("openSectionsWithErrors");
    }

    /// <summary>Each row's label as the host reads it, top to bottom, inside one section: the label's
    /// own words, not the note nested under them.</summary>
    private static List<string> RowLabels(IRenderedComponent<EditVenueDialog> cut, string section)
        => cut.FindAll("details.kh-venue-settings__section")
            .Single(d => d.QuerySelector("summary")!.TextContent.Trim() == section)
            .QuerySelectorAll(".kh-venue-settings__row, .kh-venue-settings__field, .kh-venue-queue-behaviour__rotation-row")
            .Select(row => row.QuerySelector(".kh-form-label, .kh-form-check-label, button")!)
            .Select(label => label.ChildNodes
                .Where(node => node.NodeType == AngleSharp.Dom.NodeType.Text)
                .Select(node => node.TextContent.Trim())
                .FirstOrDefault(text => text.Length > 0) ?? label.TextContent.Trim())
            .ToList();

    private IRenderedComponent<EditVenueDialog> Render(Venue? venue = null, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps =>
        {
            ps.Add(p => p.IsOpen, true)
              .Add(p => p.Venue, venue ?? new Venue { Name = "The Lounge" });

            if (onSave is not null)
                ps.Add(p => p.OnSave, onSave);
        });
}
