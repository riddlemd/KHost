using System.Text.Json.Nodes;
using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>With a host picked, Edit Venue shows tonight's values (the venue's, the host's own on top)
/// and Save is split: the main half saves the changed rows as the host's, the menu's "Save to" the
/// venue's. Either way tonight then shows what was saved.</summary>
public class EditVenueDialogHostTests : BunitContext
{
    private const string Save = ".kh-venue-edit-dialog__save-btn";
    private const string SaveForHost = ".kh-venue-edit-dialog__save .kh-split-btn__primary";
    private const string SaveToVenue = ".kh-venue-edit-dialog__save .kh-split-btn__menu button";
    private const string LyricsOffset = "#venue-lyrics-offset";
    private const string ShowQueue = "#venue-show-queue-to-guests";

    private readonly IHostsService _hosts = Substitute.For<IHostsService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly Guid _mike = Guid.NewGuid();
    private readonly List<Venue?> _saves = [];
    private readonly IScreenLayoutDraftService _drafts;

    private Venue _venue = new()
    {
        Name = "Bar 21",
        Settings = { LyricsOffsetMilliseconds = 40, ShowQueueToGuests = true, MarqueeMessage = "Happy hour" },
    };

    public EditVenueDialogHostTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs);

        Services.AddAppSettings();
        _drafts = Services.AddScreenLayoutDrafts();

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
    {
        var picked = overrides ?? new JsonObject { ["LyricsOffsetMilliseconds"] = -80 };
        _hosts.Selected.Returns(new HostSelection(_mike, "Mike", picked));
        // Stored as picked, unless a test changes them from "another console" after the dialog opens.
        StoreMikes(picked);
    }

    private void StoreMikes(JsonObject overrides)
        => _hosts.ReadOverridesAsync(_mike).Returns(_ => Task.FromResult((JsonObject)overrides.DeepClone()));

    [Fact]
    public void NoHost_APlainSave_NoTags()
    {
        var cut = Render();

        Assert.Empty(cut.FindAll(".kh-split-btn"));
        Assert.Empty(cut.FindAll(".kh-host-tag"));
        Assert.Equal("Save", cut.Find(Save).TextContent.Trim());
    }

    [Fact]
    public void AddingAVenue_OffersNoHostSide()
    {
        PickMike();

        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.Venue, null));

        Assert.Empty(cut.FindAll(".kh-split-btn"));
        Assert.Equal("Save", cut.Find(Save).TextContent.Trim());
    }

    /// <summary>No switch any more: the strip under the header holds the search alone, host or not.</summary>
    [Fact]
    public void WithAHost_TheStripIsTheSearchAlone()
    {
        PickMike();

        var strip = Render().Find(".kh-dialog__subheader .kh-venue-edit-dialog__strip");

        Assert.Equal(["kh-settings-search"], strip.Children.Select(c => c.ClassList.First()));
    }

    /// <summary>The form shows what is used tonight: the host's own value where they keep one. No host
    /// mode: the frame, the title and the venue's own fields are as without a host.</summary>
    [Fact]
    public void WithAHost_ShowsTonightsValues_InThePlainDialog()
    {
        _venue.Notes = "Side door after 10";
        PickMike();

        var cut = Render();

        Assert.Equal("-80", cut.Find(LyricsOffset).GetAttribute("value"));
        Assert.Equal("true", cut.Find(ShowQueue).GetAttribute("checked") is null ? "false" : "true");
        Assert.Equal("Edit Venue", cut.Find(".kh-dialog__header").TextContent.Trim());
        Assert.DoesNotContain("kh-venue-edit-dialog--host", cut.Find(".kh-dialog").ClassList);
        Assert.False(cut.Find(".kh-venue-settings__section--head input").HasAttribute("disabled"));
        Assert.False(cut.Find("textarea").HasAttribute("disabled"));
    }

    /// <summary>The main half saves for the host (the host at the console runs their own show); the
    /// menu offers the venue.</summary>
    [Fact]
    public void WithAHost_TheSaveIsSplit_TheHostFirst()
    {
        PickMike();

        var cut = Render();

        Assert.Empty(cut.FindAll(Save));
        Assert.Equal("Save for Mike", cut.Find(SaveForHost).TextContent.Trim());
        Assert.Equal("Save to Bar 21", Assert.Single(cut.FindAll(SaveToVenue)).TextContent.Trim());
    }

    /// <summary>The host's own rows carry "↩ Venue's" and nothing else: the button already says the
    /// value isn't the venue's, so no badge beside it.</summary>
    [Fact]
    public void TheHostsOwnRows_CarryOnlyTheWayBackToTheVenue()
    {
        PickMike();

        var tag = Render().Find("[data-host-field='LyricsOffsetMilliseconds']");

        Assert.Contains("kh-host-tag--host", tag.ClassList);
        Assert.Equal("↩ Venue's", tag.TextContent.Trim());
        Assert.Empty(tag.QuerySelectorAll(".kh-host-tag__who, .bi-person-badge"));
        Assert.Equal("Mike's own value: drop it and follow the venue again", tag.QuerySelector(".kh-host-tag__drop")!.GetAttribute("title"));
    }

    /// <summary>A section's count is the number alone; the hover says whose.</summary>
    [Fact]
    public void ASectionsCount_IsTheNumberAlone_WithWhoseInTheHover()
    {
        PickMike();

        var count = Section(Render(), "Lyrics").QuerySelector(".kh-venue-settings__host-count")!;

        Assert.Equal("1", count.TextContent.Trim());
        Assert.Equal("1 setting here is Mike's own", count.GetAttribute("title"));
    }

    /// <summary>Where a change goes is decided at Save, so a changed row is not tagged as anyone's.</summary>
    [Fact]
    public void AChangedRow_IsNotTagged()
    {
        PickMike();
        var cut = Render();

        cut.Find(ShowQueue).Change(false);

        Assert.Empty(cut.FindAll("[data-host-field='ShowQueueToGuests']"));
    }

    /// <summary>Only the host's own settings are written: what they kept, and what changed. The venue
    /// row is not, and the caller is handed nothing to store.</summary>
    [Fact]
    public async Task SaveForTheHost_StoresOnlyTheHostsOwnSettings()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();

        cut.Find(ShowQueue).Change(false);
        cut.Find(SaveForHost).Click();

        cut.WaitForAssertion(() => Assert.NotNull(stored));
        Assert.Equal(["LyricsOffsetMilliseconds", "ShowQueueToGuests"], stored!.Select(p => p.Key).Order());
        Assert.Equal(-80, stored!["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.False(stored["ShowQueueToGuests"]!.GetValue<bool>());
        Assert.Null(Assert.Single(_saves));
        await _hosts.Received(1).SaveOverridesAsync(_mike, Arg.Any<JsonObject>());
    }

    /// <summary>The name, Enabled and notes are the venue's alone: changed, they go to the venue even
    /// from the host's Save, with the venue's own settings untouched.</summary>
    [Fact]
    public void SaveForTheHost_TheVenuesOwnFields_StillGoToTheVenue()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();

        cut.Find(".kh-venue-settings__section--head input").Change("Bar 22");
        cut.Find(ShowQueue).Change(false);
        cut.Find(SaveForHost).Click();

        cut.WaitForAssertion(() => Assert.NotNull(stored));
        var venue = Assert.IsType<Venue>(Assert.Single(_saves));
        Assert.Equal("Bar 22", venue.Name);
        Assert.Equal(40, venue.Settings.LyricsOffsetMilliseconds);
        Assert.True(venue.Settings.ShowQueueToGuests);
        Assert.False(stored!["ShowQueueToGuests"]!.GetValue<bool>());
    }

    /// <summary>"Save to" the venue writes only the changed rows to it: a row the host keeps and nobody
    /// changed stays the host's, and the venue keeps its own value there.</summary>
    [Fact]
    public async Task SaveToTheVenue_WritesOnlyTheChangedRows()
    {
        PickMike();
        var cut = Render();

        cut.Find(ShowQueue).Change(false);
        cut.Find(SaveToVenue).Click();

        cut.WaitForAssertion(() => Assert.Single(_saves));
        var venue = Assert.IsType<Venue>(_saves[0]);
        Assert.False(venue.Settings.ShowQueueToGuests);
        Assert.Equal(40, venue.Settings.LyricsOffsetMilliseconds);
        await _hosts.DidNotReceive().SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<JsonObject>());
    }

    /// <summary>A double click on "Save to": the second lands while the first is still writing.</summary>
    [Fact]
    public async Task SaveToTheVenue_PressedAgainWhileSaving_SavesOnce()
    {
        PickMike();
        var hold = new TaskCompletionSource();
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, async (Venue v) => { _saves.Add(v); await hold.Task; }));

        cut.Find(ShowQueue).Change(false);
        var first = cut.Find(SaveToVenue).ClickAsync(new());
        var second = cut.Find(SaveToVenue).ClickAsync(new());
        hold.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(_saves);
    }

    /// <summary>Changing a row the host keeps and saving it to the venue drops the host's value, so
    /// tonight shows what was saved.</summary>
    [Fact]
    public void SaveToTheVenue_ARowTheHostKeeps_DropsTheirValue()
    {
        PickMike(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false });
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();

        cut.Find(LyricsOffset).Change("10");
        cut.Find(SaveToVenue).Click();

        cut.WaitForAssertion(() => Assert.NotNull(stored));
        Assert.Equal(10, Assert.IsType<Venue>(Assert.Single(_saves)).Settings.LyricsOffsetMilliseconds);
        Assert.Equal(["TippingEnabled"], stored!.Select(p => p.Key));
    }

    /// <summary>A venue Save the store refuses (a taken name) leaves the host's settings alone.</summary>
    [Fact]
    public async Task SaveToTheVenue_Refused_TouchesNoHostSettings()
    {
        PickMike();
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue _) => throw new KHostException("Name taken", "Pick another", "T-1")));

        cut.Find(LyricsOffset).Change("10");
        cut.Find(SaveToVenue).Click();

        await _hosts.DidNotReceive().SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<JsonObject>());
    }

    /// <summary>The host's Save with a renamed venue the store refuses (a taken name) saves nothing for
    /// the host either: the dialog stays open on the whole edit.</summary>
    [Fact]
    public async Task SaveForTheHost_ARenameRefused_TouchesNoHostSettings()
    {
        PickMike();
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue _) => throw new KHostException("Name taken", "Pick another", "T-1")));

        cut.Find(".kh-venue-settings__section--head input").Change("Bar 22");
        cut.Find(ShowQueue).Change(false);
        cut.Find(SaveForHost).Click();

        await _hosts.DidNotReceive().SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<JsonObject>());
    }

    /// <summary>A refused save, then a save the other way: the second writes only its own. "Save to"
    /// refused (a taken name) once left the changed rows in the dialog's copy of the venue, so a
    /// "Save for Mike" after fixing the name put Mike's rows into the venue, for every host.</summary>
    [Fact]
    public async Task SaveToTheVenue_Refused_ThenSaveForTheHost_LeavesTheVenuesSettingsAlone()
    {
        PickMike();
        _hosts.SaveOverridesAsync(_mike, Arg.Any<JsonObject>()).Returns(Task.CompletedTask);
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue v) =>
            {
                if (v?.Name == "The Loft") throw new KHostException("Name taken", "Pick another", "T-1");
                _saves.Add(v);
            }));

        cut.Find(ShowQueue).Change(false);
        cut.Find(".kh-venue-settings__section--head input").Change("The Loft");
        await cut.Find(SaveToVenue).ClickAsync(new());
        cut.Find(".kh-venue-settings__section--head input").Change("Bar 22");
        await cut.Find(SaveForHost).ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Single(_saves));
        var venue = Assert.IsType<Venue>(_saves[0]);
        Assert.Equal("Bar 22", venue.Name);
        Assert.True(venue.Settings.ShowQueueToGuests);
    }

    /// <summary>The same the other way round: "Save for Mike" with a taken name, then "Save to" the venue.</summary>
    [Fact]
    public async Task SaveForTheHost_Refused_ThenSaveToTheVenue_WritesOnlyTheChangedRows()
    {
        PickMike();
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue v) =>
            {
                if (v?.Name == "The Loft") throw new KHostException("Name taken", "Pick another", "T-1");
                _saves.Add(v);
            }));

        cut.Find(".kh-venue-settings__section--head input").Change("The Loft");
        await cut.Find(SaveForHost).ClickAsync(new());
        cut.Find(".kh-venue-settings__section--head input").Change("Bar 22");
        cut.Find(ShowQueue).Change(false);
        await cut.Find(SaveToVenue).ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Single(_saves));
        var venue = Assert.IsType<Venue>(_saves[0]);
        Assert.Equal("Bar 22", venue.Name);
        Assert.False(venue.Settings.ShowQueueToGuests);
        Assert.Equal(40, venue.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>The store refusing the name is said under the Name box, shown as any refused Save is
    /// (the Venue area brought up, a search hiding it cleared), and nothing is saved for the host.</summary>
    [Fact]
    public async Task SaveForTheHost_TheStoreRefusingTheName_IsSaidUnderIt_AndNothingIsSavedForTheHost()
    {
        PickMike();
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue _) => throw new KHostException("There is already a venue called “The Loft”.", "Pick another.", "KH-VENUE-NAME-TAKEN") { Field = "Name" }));

        cut.Find(".kh-venue-settings__section--head input").Change("The Loft");
        cut.Find(ShowQueue).Change(false);
        await cut.Find(SaveForHost).ClickAsync(new());

        Assert.Contains("There is already a venue called “The Loft”.", cut.Find(".kh-venue-settings__section--head .validation-message").TextContent);
        Assert.Contains(JSInterop.Invocations, call => call.Identifier == "showVenueErrors");
        await _hosts.DidNotReceive().SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<JsonObject>());
    }

    /// <summary>Saving here changes only what changed here: one of Mike's settings changed from another
    /// console while the dialog was open stays his.</summary>
    [Fact]
    public async Task SaveForTheHost_KeepsWhatAnotherConsoleChangedMeanwhile()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();
        StoreMikes(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false });

        cut.Find(ShowQueue).Change(false);
        await cut.Find(SaveForHost).ClickAsync(new());

        Assert.False(stored!["TippingEnabled"]!.GetValue<bool>());
        Assert.False(stored["ShowQueueToGuests"]!.GetValue<bool>());
        Assert.Equal(-80, stored["LyricsOffsetMilliseconds"]!.GetValue<int>());
    }

    [Fact]
    public async Task SaveToTheVenue_KeepsWhatAnotherConsoleChangedMeanwhile()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();
        StoreMikes(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false });

        cut.Find(LyricsOffset).Change("10");
        await cut.Find(SaveToVenue).ClickAsync(new());

        Assert.Equal(["TippingEnabled"], stored!.Select(p => p.Key));
    }

    [Fact]
    public void Dropping_FollowsTheVenueAgain()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();

        cut.Find("[data-host-field='LyricsOffsetMilliseconds'] .kh-host-tag__drop").Click();

        Assert.Equal("40", cut.Find(LyricsOffset).GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-host-field='LyricsOffsetMilliseconds']"));

        cut.Find(SaveForHost).Click();
        cut.WaitForAssertion(() => Assert.NotNull(stored));
        Assert.Empty(stored!);
    }

    /// <summary>A drop is the host's: saved to the venue too, the host loses that value.</summary>
    [Fact]
    public void Dropping_ThenSaveToTheVenue_StillDropsIt()
    {
        PickMike();
        JsonObject? stored = null;
        _hosts.SaveOverridesAsync(_mike, Arg.Do<JsonObject>(o => stored = o)).Returns(Task.CompletedTask);
        var cut = Render();

        cut.Find("[data-host-field='LyricsOffsetMilliseconds'] .kh-host-tag__drop").Click();
        cut.Find(SaveToVenue).Click();

        cut.WaitForAssertion(() => Assert.NotNull(stored));
        Assert.Empty(stored!);
        Assert.Equal(40, Assert.IsType<Venue>(Assert.Single(_saves)).Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>With the draft on the room's screen, ↩ Venue's on the layout sends the venue's
    /// layout there too, so the room shows what the dialog now shows.</summary>
    [Fact]
    public void DroppingTheLayout_WhileTheDraftShows_PutsTheVenuesLayoutOnTheScreen()
    {
        var venueLayout = ScreenLayouts.Resolve(_venue.Settings);
        var venueSlot = venueLayout.Find(ScreenItem.VenueLogo).Slot;
        var hostSlot = venueSlot == ScreenSlot.Top ? ScreenSlot.Bottom : ScreenSlot.Top;
        var hostLayout = venueLayout.Copy();
        hostLayout.Find(ScreenItem.VenueLogo).Slot = hostSlot;
        ScreenLayouts.Tidy(hostLayout);
        PickMike(VenueSettingsOverrides.Pick(new Venue.VenueSettings { ScreenLayout = hostLayout }, ["ScreenLayout"]));
        var cut = Render();
        cut.Find("#venue-screen-layout-draft").Change(true);
        Assert.Equal(hostSlot, Assert.Single(DraftsShown()).Find(ScreenItem.VenueLogo).Slot);

        cut.Find("[data-host-field='Layout'] .kh-host-tag__drop").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, DraftsShown().Count), TimeSpan.FromSeconds(5));
        Assert.Equal(venueSlot, DraftsShown()[^1].Find(ScreenItem.VenueLogo).Slot);
    }

    /// <summary>With the draft shown, a drop of another row sends nothing new to the room's screen.</summary>
    [Fact]
    public void DroppingAnotherRow_WhileTheDraftShows_SendsNothingNewToTheScreen()
    {
        PickMikeWithALayout();
        var cut = Render();
        cut.Find("#venue-screen-layout-draft").Change(true);

        cut.Find("[data-host-field='LyricsOffsetMilliseconds'] .kh-host-tag__drop").Click();

        Assert.Single(DraftsShown());
    }

    /// <summary>With no draft shown, dropping the layout leaves the room's screen alone.</summary>
    [Fact]
    public void DroppingTheLayout_WithNoDraftShown_SendsNothingToTheScreen()
    {
        PickMikeWithALayout();
        var cut = Render();

        cut.Find("[data-host-field='Layout'] .kh-host-tag__drop").Click();

        Assert.Empty(cut.FindAll("[data-host-field='Layout']"));
        Assert.Empty(DraftsShown());
    }

    /// <summary>Mike keeps his own layout (no venue logo) and lyrics offset.</summary>
    private void PickMikeWithALayout()
    {
        var hostLayout = ScreenLayouts.Resolve(_venue.Settings).Copy();
        hostLayout.Find(ScreenItem.VenueLogo).Slot = ScreenSlot.Off;
        PickMike(VenueSettingsOverrides.Pick(new Venue.VenueSettings { ScreenLayout = hostLayout, LyricsOffsetMilliseconds = -80 },
            ["ScreenLayout", "LyricsOffsetMilliseconds"]));
    }

    private List<ScreenLayout> DraftsShown()
        => [.. _drafts.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IScreenLayoutDraftService.ShowAsync))
            .Select(c => (ScreenLayout)c.GetArguments()[1]!)];

    /// <summary>The screen layout is one setting: a host's layout marks the whole section.</summary>
    [Fact]
    public void AHostsLayout_MarksTheLayoutSection()
    {
        PickMike(VenueSettingsOverrides.Pick(new Venue.VenueSettings { ScreenLayout = new ScreenLayout() }, ["ScreenLayout"]));

        var title = Section(Render(), "Layout").QuerySelector(".kh-venue-settings__section-title")!;

        Assert.NotNull(title.QuerySelector("[data-host-field='Layout']"));
        Assert.Equal("1", title.QuerySelector(".kh-venue-settings__host-count")!.TextContent.Trim());
    }

    [Fact]
    public void Sections_CountTheHostsSettings()
    {
        PickMike(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false });
        var cut = Render();

        Assert.Equal("1", Count(cut, "Lyrics"));
        Assert.Equal("1", Count(cut, "Singers & guests"));
        Assert.Null(Count(cut, "Playback"));

        cut.Find("[data-host-field='TippingEnabled'] .kh-host-tag__drop").Click();
        Assert.Null(Count(cut, "Singers & guests"));
    }

    /// <summary>An area not shown still says how many of its settings are the host's, so nobody has
    /// to open every area to find them.</summary>
    [Fact]
    public void Areas_CountTheHostsSettings()
    {
        PickMike(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["StopFadeSeconds"] = 2, ["TippingEnabled"] = false });
        var cut = Render();

        cut.WaitForAssertion(() => Assert.Equal("2", AreaCount(cut, "songs")));
        Assert.Equal("1", AreaCount(cut, "queue"));
        Assert.Null(AreaCount(cut, "screen"));
        Assert.Equal("2 settings here are Mike's own", cut.Find(".kh-venue-edit-dialog__area-btn[data-area='songs'] .kh-venue-edit-dialog__area-count").GetAttribute("title"));

        cut.Find("[data-host-field='TippingEnabled'] .kh-host-tag__drop").Click();
        cut.WaitForAssertion(() => Assert.Null(AreaCount(cut, "queue")));
    }

    /// <summary>The section titles the sections test pins stay as they were with a host picked.</summary>
    [Fact]
    public void Sections_KeepTheirTitlesBesideTheCount()
        => Assert.StartsWith("Lyrics", Section(Render(), "Lyrics").QuerySelector(".kh-venue-settings__section-title")!.TextContent.Trim());

    /// <summary>Opening on tonight's values is no edit: Esc closes without asking.</summary>
    [Fact]
    public async Task OpeningWithAHost_LeavesNothingUnsaved()
    {
        PickMike();
        var cut = Render();

        cut.Find("[data-kh-escape]").Click();

        await _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
    }

    [Fact]
    public async Task AChange_AsksBeforeEscCloses()
    {
        PickMike();
        var cut = Render();

        cut.Find(ShowQueue).Change(false);
        cut.Find("[data-kh-escape]").Click();

        await _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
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
            Settings = { MarqueeEnabled = true, WarnOnDuplicateSong = true, QrCodeSource = "karafun", LyricWordFilterEnabled = true, IdleScreen = IdleScreen.Visualization },
        };
        PickMike(VenueSettingsOverrides.Pick(_venue.Settings, EditVenueModel.SettingsKeys.Values));

        var tagged = Render().FindAll("[data-host-field]")
            .SelectMany(tag => tag.GetAttribute("data-host-field")!.Split(' '))
            .ToHashSet();

        Assert.Equal(EditVenueModel.SettingsKeys.Keys.Order(), tagged.Order());
    }

    private static AngleSharp.Dom.IElement Section(IRenderedComponent<EditVenueDialog> cut, string title)
        => cut.FindAll(".kh-venue-settings__section")
            .Single(d => d.QuerySelector(".kh-venue-settings__section-title") is { } t && t.ChildNodes
                .Where(n => n.NodeType == AngleSharp.Dom.NodeType.Text)
                .Select(n => n.TextContent.Trim())
                .FirstOrDefault(t => t.Length > 0) == title);

    private static string? Count(IRenderedComponent<EditVenueDialog> cut, string title)
        => Section(cut, title).QuerySelector(".kh-venue-settings__host-count")?.TextContent.Trim();

    private static string? AreaCount(IRenderedComponent<EditVenueDialog> cut, string area)
        => cut.Find($".kh-venue-edit-dialog__area-btn[data-area='{area}']").QuerySelector(".kh-venue-edit-dialog__area-count")?.TextContent.Trim();

    private IRenderedComponent<EditVenueDialog> Render()
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, _venue)
            .Add(p => p.OnSave, (Venue v) => _saves.Add(v)));
}
