using System.Text.Json.Nodes;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>One dialog, two targets: with a host picked, Edit Venue opens on the venue as before and
/// a switch turns it to the host's own settings; Save stores only the target in view.</summary>
public class EditVenueDialogHostTests : BunitContext
{
    private const string Target = ".kh-venue-edit-dialog__target";
    private const string ToHost = ".kh-venue-edit-dialog__target-host";
    private const string ToVenue = ".kh-venue-edit-dialog__target-venue";
    private const string Save = ".kh-venue-edit-dialog__save-btn";
    private const string LyricsOffset = "#venue-lyrics-offset";
    private const string ShowQueue = "#venue-show-queue-to-guests";

    private readonly IHostsService _hosts = Substitute.For<IHostsService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly Guid _mike = Guid.NewGuid();
    private readonly List<Venue?> _saves = [];

    private Venue _venue = new()
    {
        Name = "Bar 21",
        Settings = { LyricsOffsetMilliseconds = 40, ShowQueueToGuests = true, MarqueeMessage = "Happy hour" },
    };

    public EditVenueDialogHostTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs);

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();
        var breakMusic = Substitute.For<IBreakMusicService>();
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
        Services.AddSingleton(_hosts);
    }

    /// <summary>Mike, tonight's host, keeps his own lyrics offset.</summary>
    private void PickMike(JsonObject? overrides = null)
        => _hosts.Selected.Returns(new HostSelection(_mike, "Mike", overrides ?? new JsonObject { ["LyricsOffsetMilliseconds"] = -80 }));

    [Fact]
    public void NoHost_TheDialogIsAsItWas()
    {
        var cut = Render();

        Assert.Empty(cut.FindAll(Target));
        Assert.Empty(cut.FindAll(".kh-host-tag"));
        Assert.Equal("Save", cut.Find(Save).TextContent.Trim());
    }

    /// <summary>The settings search is in the strip under the header, which stays put while the body
    /// scrolls; with no host it is the strip's only content.</summary>
    [Fact]
    public void NoHost_TheSearchIsTheStripUnderTheHeader()
    {
        var strip = Render().Find(".kh-dialog__subheader .kh-venue-edit-dialog__strip");

        Assert.NotNull(strip.QuerySelector(".kh-settings-search input[type=search]"));
        Assert.Empty(strip.QuerySelectorAll(Target));
    }

    /// <summary>One line: the "Saving to" switch on the left, the search on the right. No sentence
    /// explaining where changes go; the switch says it.</summary>
    [Fact]
    public void WithAHost_TheSwitchThenTheSearch_OnOneLine_NoNote()
    {
        PickMike();

        var cut = Render();
        var strip = cut.Find(".kh-dialog__subheader .kh-venue-edit-dialog__strip");

        Assert.Equal(["kh-venue-edit-dialog__target", "kh-settings-search"],
            strip.Children.Select(c => c.ClassList.First()));
        Assert.Empty(cut.FindAll(".kh-venue-edit-dialog__target-note"));

        cut.Find(ToHost).Click();
        Assert.Empty(cut.FindAll(".kh-venue-edit-dialog__target-note"));
    }

    [Fact]
    public void AddingAVenue_OffersNoHostSide()
    {
        PickMike();

        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Venue, null));

        Assert.Empty(cut.FindAll(Target));
    }

    [Fact]
    public void WithAHost_OpensOnTheVenuesOwnSettings()
    {
        PickMike();

        var cut = Render();

        Assert.Equal("true", cut.Find(ToVenue).GetAttribute("aria-pressed"));
        Assert.Contains("Venue: Bar 21", cut.Find(ToVenue).TextContent);
        Assert.Contains("Host: Mike", cut.Find(ToHost).TextContent);
        Assert.Equal("40", cut.Find(LyricsOffset).GetAttribute("value"));
        Assert.Equal("Save", cut.Find(Save).TextContent.Trim());
        Assert.DoesNotContain("as Mike", cut.Find(".kh-dialog__header").TextContent);
    }

    [Fact]
    public void VenueMode_MarksWhatTheHostOverrides_WithNoWayToDropIt()
    {
        PickMike();

        var tag = Render().Find("[data-host-field='LyricsOffsetMilliseconds']");

        Assert.Contains("kh-host-tag--venue", tag.ClassList);
        Assert.Contains("Mike overrides this: Mike's value is used tonight, not this one", tag.TextContent);
        Assert.Empty(tag.QuerySelectorAll(".kh-host-tag__drop"));
    }

    [Fact]
    public async Task VenueMode_Save_SavesTheVenueAndNotTheHost()
    {
        PickMike();
        var cut = Render();

        cut.Find(LyricsOffset).Change("10");
        cut.Find(Save).Click();

        cut.WaitForAssertion(() => Assert.Equal(10, Assert.IsType<Venue>(Assert.Single(_saves)).Settings.LyricsOffsetMilliseconds));
        await _hosts.DidNotReceive().SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<JsonObject>());
    }

    [Fact]
    public void HostMode_ShowsTheHostsView_FramedAndRetitled()
    {
        PickMike();
        var cut = Render();

        cut.Find(ToHost).Click();

        Assert.Equal("-80", cut.Find(LyricsOffset).GetAttribute("value"));
        Assert.Equal("true", cut.Find(ToHost).GetAttribute("aria-pressed"));
        Assert.Contains("Edit Venue — as Mike", cut.Find(".kh-dialog__header").TextContent);
        Assert.Equal("Save for Mike", cut.Find(Save).TextContent.Trim());
        Assert.Contains("kh-venue-edit-dialog--host", cut.Find(".kh-dialog").ClassList);
    }

    [Fact]
    public void HostMode_ChangingARow_MakesItTheHosts()
    {
        PickMike();
        var cut = Render();
        cut.Find(ToHost).Click();
        Assert.Empty(cut.FindAll("[data-host-field='ShowQueueToGuests']"));

        cut.Find(ShowQueue).Change(false);

        var tag = cut.Find("[data-host-field='ShowQueueToGuests']");
        Assert.Contains("kh-host-tag--host", tag.ClassList);
        Assert.NotEmpty(tag.QuerySelectorAll(".kh-host-tag__drop"));
    }

    /// <summary>Only the host's own settings are written: what they kept, and what changed. The venue
    /// row is not, and the caller is handed nothing to store.</summary>
    [Fact]
    public async Task HostMode_Save_StoresOnlyTheHostsOwnSettings()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();
        cut.Find(ToHost).Click();

        cut.Find(ShowQueue).Change(false);
        cut.Find(Save).Click();

        cut.WaitForAssertion(() => Assert.NotNull(stored));
        Assert.Equal(["LyricsOffsetMilliseconds", "ShowQueueToGuests"], stored!.Select(p => p.Key).Order());
        Assert.Equal(-80, stored!["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.False(stored["ShowQueueToGuests"]!.GetValue<bool>());
        Assert.Null(Assert.Single(_saves));
        await _hosts.Received(1).SaveOverridesAsync(_mike, Arg.Any<JsonObject>());
    }

    [Fact]
    public void HostMode_Dropping_FollowsTheVenueAgain()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();
        cut.Find(ToHost).Click();

        cut.Find("[data-host-field='LyricsOffsetMilliseconds'] .kh-host-tag__drop").Click();

        Assert.Equal("40", cut.Find(LyricsOffset).GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-host-field='LyricsOffsetMilliseconds']"));

        cut.Find(Save).Click();
        cut.WaitForAssertion(() => Assert.NotNull(stored));
        Assert.Empty(stored!);
    }

    /// <summary>Changing a row back to what it was is no change: the row follows the venue as before.</summary>
    [Fact]
    public void HostMode_ARowChangedBack_IsNotTheHosts()
    {
        PickMike();
        var cut = Render();
        cut.Find(ToHost).Click();

        cut.Find(ShowQueue).Change(false);
        cut.Find(ShowQueue).Change(true);

        Assert.Empty(cut.FindAll("[data-host-field='ShowQueueToGuests']"));
    }

    /// <summary>A row whose section draws it alone (not the dialog) still turns the host's at once,
    /// and its section counts it.</summary>
    [Fact]
    public void HostMode_ARowInASection_TurnsTheHostsAndIsCounted()
    {
        PickMike(new JsonObject { ["TippingEnabled"] = false });
        var cut = Render();
        cut.Find(ToHost).Click();
        Assert.Null(Count(cut, "General"));

        cut.Find(LyricsOffset).Change("10");

        Assert.Contains("kh-host-tag--host", cut.Find("[data-host-field='LyricsOffsetMilliseconds']").ClassList);
        Assert.Equal("1 Mike", Count(cut, "General"));
    }

    /// <summary>The screen layout is one setting: a host's layout marks the whole section.</summary>
    [Fact]
    public void AHostsLayout_MarksTheScreenLayoutSection()
    {
        PickMike(VenueSettingsOverrides.Pick(new Venue.VenueSettings { ScreenLayout = new ScreenLayout() }, ["ScreenLayout"]));

        var summary = Section(Render(), "Screen layout").QuerySelector("summary")!;

        Assert.NotNull(summary.QuerySelector("[data-host-field='Layout']"));
        Assert.Equal("1 Mike", summary.QuerySelector(".kh-venue-settings__host-count")!.TextContent.Trim());
    }

    /// <summary>The venue's own notes show as they are, though host mode cannot change them.</summary>
    [Fact]
    public void HostMode_ShowsTheVenuesOwnNotes()
    {
        _venue.Notes = "Side door after 10";
        PickMike();
        var cut = Render();

        cut.Find(ToHost).Click();

        Assert.Equal("Side door after 10", cut.Find("textarea").GetAttribute("value") ?? cut.Find("textarea").TextContent);
    }

    [Fact]
    public void Sections_CountTheHostsSettings_InBothModes()
    {
        PickMike();
        var cut = Render();

        Assert.Equal("1 Mike", Count(cut, "General"));
        Assert.Null(Count(cut, "Guests on their phones"));

        cut.Find(ToHost).Click();
        cut.Find(ShowQueue).Change(false);

        Assert.Equal("1 Mike", Count(cut, "General"));
        Assert.Equal("1 Mike", Count(cut, "Guests on their phones"));
    }

    /// <summary>The section titles the sections test pins stay as they were with a host picked.</summary>
    [Fact]
    public void Sections_KeepTheirTitlesBesideTheCount()
        => Assert.StartsWith("General", Section(Render(), "General").QuerySelector("summary")!.TextContent.Trim());

    /// <summary>Flipping the switch and back is not an edit: Esc closes without asking.</summary>
    [Fact]
    public async Task Switching_AndBack_LeavesNothingUnsaved()
    {
        PickMike();
        var cut = Render();

        cut.Find(ToHost).Click();
        cut.Find(ToVenue).Click();
        cut.Find("[data-kh-escape]").Click();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
    }

    [Fact]
    public async Task Switching_ToTheHost_IsNoChangeOnItsOwn()
    {
        PickMike();
        var cut = Render();

        cut.Find(ToHost).Click();
        cut.Find("[data-kh-escape]").Click();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
    }

    [Fact]
    public async Task AChangeInHostMode_AsksBeforeEscCloses()
    {
        PickMike();
        var cut = Render();

        cut.Find(ToHost).Click();
        cut.Find(ShowQueue).Change(false);
        cut.Find(ToVenue).Click();
        cut.Find("[data-kh-escape]").Click();

        await _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
    }

    /// <summary>The venue's own name, switch and notes are not settings a host can own.</summary>
    [Fact]
    public void HostMode_LeavesTheVenuesOwnFieldsAlone()
    {
        PickMike();
        var cut = Render();

        cut.Find(ToHost).Click();

        Assert.True(cut.Find(".kh-venue-settings__section--head input").HasAttribute("disabled"));
        Assert.True(cut.Find("textarea").HasAttribute("disabled"));
    }

    /// <summary>Every field that writes a venue setting carries the tag, so the host can see each one
    /// they own: a field added for a new setting fails here until its row has a tag.</summary>
    [Fact]
    public void EverySettingsField_HasATag()
    {
        _venue = new Venue
        {
            Name = "Bar 21",
            // Every row a switch hides, shown.
            Settings = { MarqueeEnabled = true, WarnOnDuplicateSong = true, QrCodeSource = "karafun" },
        };
        PickMike(VenueSettingsOverrides.Pick(_venue.Settings, EditVenueModel.SettingsKeys.Values));

        var tagged = Render().FindAll("[data-host-field]")
            .SelectMany(tag => tag.GetAttribute("data-host-field")!.Split(' '))
            .ToHashSet();

        Assert.Equal(EditVenueModel.SettingsKeys.Keys.Order(), tagged.Order());
    }

    private static AngleSharp.Dom.IElement Section(IRenderedComponent<EditVenueDialog> cut, string title)
        => cut.FindAll("details.kh-venue-settings__section")
            .Single(d => d.QuerySelector("summary")!.ChildNodes
                .Where(n => n.NodeType == AngleSharp.Dom.NodeType.Text)
                .Select(n => n.TextContent.Trim())
                .FirstOrDefault(t => t.Length > 0) == title);

    private static string? Count(IRenderedComponent<EditVenueDialog> cut, string title)
        => Section(cut, title).QuerySelector(".kh-venue-settings__host-count")?.TextContent.Trim();

    private IRenderedComponent<EditVenueDialog> Render()
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue v) => _saves.Add(v)));
}
