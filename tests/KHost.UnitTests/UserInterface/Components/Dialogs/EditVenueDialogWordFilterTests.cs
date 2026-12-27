using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Edit Venue → Songs &amp; music → Word filter: the switch, and the list of words it
/// replaces, which starts as the built-in list and is folded each time the dialog opens.</summary>
public class EditVenueDialogWordFilterTests : BunitContext
{
    private const string Switch = "#venue-lyric-word-filter";
    private const string WordInputs = ".kh-venue-word-filter__table tbody tr td:first-child input";
    private const string Toggle = "#venue-word-filter-toggle";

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
        cut.Find(Toggle).Click();

        Assert.Equal(LyricWordFilter.BuiltIn().Select(w => w.Word), cut.FindAll(WordInputs).Select(i => i.GetAttribute("value")));
    }

    /// <summary>Switched on, the list's folded row appears with the word count; the words stay hidden.</summary>
    [Fact]
    public void TurningItOn_ShowsTheFoldedList()
    {
        var cut = Render();

        cut.Find(Switch).Change(true);

        Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-expanded"));
        Assert.Equal($"{LyricWordFilter.BuiltIn().Count} words", cut.Find(".kh-venue-word-filter__count").TextContent.Trim());
        Assert.Empty(cut.FindAll(WordInputs));
    }

    /// <summary>However it was left, the list is folded when Edit Venue opens.</summary>
    [Fact]
    public void Opening_FoldsTheList_EvenIfItWasOpenLastTime()
    {
        var first = Render(new Venue.VenueSettings { LyricWordFilterEnabled = true });
        first.Find(Toggle).Click();
        Assert.NotEmpty(first.FindAll(WordInputs));

        var again = Render(new Venue.VenueSettings { LyricWordFilterEnabled = true });

        Assert.Equal("false", again.Find(Toggle).GetAttribute("aria-expanded"));
        Assert.Empty(again.FindAll(WordInputs));
        Assert.Empty(again.FindAll("#venue-word-filter-new"));
    }

    [Fact]
    public void TheToggle_OpensThenFoldsTheList()
    {
        var cut = Render(new Venue.VenueSettings { LyricWordFilterEnabled = true });

        cut.Find(Toggle).Click();
        Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-expanded"));
        Assert.NotEmpty(cut.FindAll(WordInputs));
        Assert.NotEmpty(cut.FindAll("#venue-word-filter-new"));

        cut.Find(Toggle).Click();
        Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(WordInputs));
    }

    [Theory]
    [InlineData(0, "none")]
    [InlineData(1, "1 word")]
    [InlineData(3, "3 words")]
    public void TheFoldedRow_CountsTheWords(int count, string expected)
    {
        var cut = Render(new Venue.VenueSettings
        {
            LyricWordFilterEnabled = true,
            LyricWordReplacements = new LyricWordReplacements { Words = [.. Enumerable.Range(0, count).Select(i => new LyricWordReplacement { Word = $"w{i}" })] },
        });

        Assert.Equal(expected, cut.Find(".kh-venue-word-filter__count").TextContent.Trim());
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

        cut.Find(Toggle).Click();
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

        cut.Find(Toggle).Click();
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

        cut.Find(Toggle).Click();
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

        cut.Find(Toggle).Click();
        cut.FindAll(".kh-venue-word-filter__actions button").Single(b => b.TextContent.Contains("Restore")).Click();
        await cut.Find("form").SubmitAsync();

        Assert.Null(saved!.Settings.LyricWordReplacements);
    }

    /// <summary>The filter matches one sung word at a time, so a phrase is refused, under the list,
    /// and the folded list opens so the row can be fixed.</summary>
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
        Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-expanded"));
        Assert.Contains("two words", cut.FindAll(WordInputs).Select(i => i.GetAttribute("value")));
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings? settings = null, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings ?? new Venue.VenueSettings() })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
