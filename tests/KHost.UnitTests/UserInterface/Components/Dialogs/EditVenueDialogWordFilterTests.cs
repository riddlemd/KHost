using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Edit Venue → Songs &amp; music → Word filter: the switch, and the list of words it
/// replaces, which starts as the built-in list.</summary>
public class EditVenueDialogWordFilterTests : BunitContext
{
    private const string Switch = "#venue-lyric-word-filter";
    private const string WordInputs = ".kh-venue-word-filter__table tbody tr td:first-child input";

    public EditVenueDialogWordFilterTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();

        var library = Substitute.For<IBreakMusicProvider>();
        library.DisplayName.Returns("Library");
        library.SourceName.Returns("LibraryBreakMusicProviderStub");
        var breakMusic = Substitute.For<IBreakMusicService>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider> { library });
        breakMusic.ActiveProvider.Returns(library);
        breakMusic.LibraryProvider.Returns(library);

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
    public void Off_ShowsNoList()
    {
        var cut = Render();

        Assert.False(cut.Find(Switch).HasAttribute("checked"));
        Assert.Empty(cut.FindAll(".kh-venue-word-filter"));
    }

    /// <summary>A venue that never saved a list is offered the built-in one, row for row.</summary>
    [Fact]
    public void On_ListsTheBuiltInWords_ForAVenueWithNoneOfItsOwn()
    {
        var cut = Render(new Venue.VenueSettings { LyricWordFilterEnabled = true });

        Assert.Equal(LyricWordFilter.BuiltIn().Select(w => w.Word), cut.FindAll(WordInputs).Select(i => i.GetAttribute("value")));
    }

    [Fact]
    public void TurningItOn_ShowsTheList()
    {
        var cut = Render();

        cut.Find(Switch).Change(true);

        Assert.NotEmpty(cut.FindAll(WordInputs));
    }

    /// <summary>Saved unchanged, the built-in list stays unset, so the venue keeps following it.</summary>
    [Fact]
    public async Task Saving_TheBuiltInListUnchanged_KeepsFollowingIt()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(Switch).Change(true);
        await cut.Find("form").SubmitAsync();

        Assert.True(saved!.Settings.LyricWordFilterEnabled);
        Assert.Null(saved.Settings.LyricWordReplacements);
    }

    [Fact]
    public async Task Saving_AnAddedWord_StoresTheVenuesOwnList()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { LyricWordFilterEnabled = true }, venue => saved = venue);

        cut.Find("#venue-word-filter-new").Click();
        var rows = cut.FindAll(".kh-venue-word-filter__table tbody tr");
        rows[^1].QuerySelectorAll("input")[0].Change(" damn ");
        cut.FindAll(".kh-venue-word-filter__table tbody tr")[^1].QuerySelectorAll("input")[1].Change("darn");
        await cut.Find("form").SubmitAsync();

        var words = saved!.Settings.LyricWordReplacements!.Words;
        Assert.Equal(LyricWordFilter.BuiltIn().Count + 1, words.Count);
        Assert.Equal(("damn", "darn"), (words[^1].Word, words[^1].Replacement));
    }

    [Fact]
    public async Task Removing_AWord_LeavesItOutOfTheSavedList()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings { LyricWordFilterEnabled = true }, venue => saved = venue);
        var first = LyricWordFilter.BuiltIn()[0].Word;

        cut.Find(".kh-venue-word-filter__table tbody tr button[title='Remove']").Click();
        await cut.Find("form").SubmitAsync();

        Assert.DoesNotContain(saved!.Settings.LyricWordReplacements!.Words, w => w.Word == first);
    }

    [Fact]
    public async Task RemovingEveryWord_SavesAnEmptyList_NotTheBuiltInOne()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings
        {
            LyricWordFilterEnabled = true,
            LyricWordReplacements = new LyricWordReplacements { Words = [new LyricWordReplacement { Word = "damn" }] },
        }, venue => saved = venue);

        cut.Find(".kh-venue-word-filter__table tbody tr button[title='Remove']").Click();
        Assert.NotEmpty(cut.FindAll(".kh-venue-word-filter__empty"));
        await cut.Find("form").SubmitAsync();

        Assert.Empty(saved!.Settings.LyricWordReplacements!.Words);
    }

    [Fact]
    public async Task RestoringTheBuiltInList_GoesBackToFollowingIt()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings
        {
            LyricWordFilterEnabled = true,
            LyricWordReplacements = new LyricWordReplacements { Words = [new LyricWordReplacement { Word = "damn" }] },
        }, venue => saved = venue);

        cut.FindAll(".kh-venue-word-filter__actions button").Single(b => b.TextContent.Contains("Restore")).Click();
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.LyricWordReplacements);
    }

    /// <summary>The filter matches one sung word at a time, so a phrase is refused, under the list.</summary>
    [Fact]
    public async Task Saving_APhrase_IsRefused_UnderTheList()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings
        {
            LyricWordFilterEnabled = true,
            LyricWordReplacements = new LyricWordReplacements { Words = [new LyricWordReplacement { Word = "two words" }] },
        }, venue => saved = venue);

        await cut.Find("form").SubmitAsync();

        Assert.Null(saved);
        Assert.Contains("One word per row", cut.Find(".kh-venue-word-filter .validation-message").TextContent);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings? settings = null, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings ?? new Venue.VenueSettings() })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
