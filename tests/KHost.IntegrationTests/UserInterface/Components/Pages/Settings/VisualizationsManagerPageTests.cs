using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Visualizations;
using KHost.UserInterface.Components;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.UserInterface.Components.Pages.Settings;

/// <summary>Driven through the page's own controls, onto the real service and a real database, so
/// what a click saves is what is read back.</summary>
[Trait("Category", "Database")]
public class VisualizationsManagerPageTests : BunitContext
{
    private readonly SqliteTestDatabase _database = new();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly VisualizationPlaylistService _playlists;
    private readonly IVisualiserPresetService _presets = Substitute.For<IVisualiserPresetService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IMediaUploader _uploader = Substitute.For<IMediaUploader>();
    private readonly IVideoBackdropService _backdrops = Substitute.For<IVideoBackdropService>();
    private readonly Media _waves = new() { Id = Guid.NewGuid(), Title = "Waves", FilePath = "/videos/waves.mp4", Type = MediaType.Video };
    private Func<Task>? _confirm;

    public VisualizationsManagerPageTests()
    {
        this.AddKHostTestDefaults(broker: _broker, flash: _flash, dialogs: _dialogs, media: _media);

        _playlists = new VisualizationPlaylistService(NullLogger<VisualizationPlaylistService>.Instance,
            new VisualizationPlaylistRepository(_database, NullLogger<BaseRepository<VisualisationPlaylist>>.Instance), _broker);

        _presets.ReadAll().Returns(
        [
            new VisualiserPreset { Name = "Rovastar - Oozing Resistance", Source = VisualiserPresetSource.Bundled },
            new VisualiserPreset { Name = "_Mig_049", Source = VisualiserPresetSource.Bundled },
            new VisualiserPreset { Name = "My Swirl", Source = VisualiserPresetSource.Imported, ImportedUtc = DateTime.UtcNow },
            // Last here, so a select that lists them first does so by grouping, not by input order.
            new VisualiserPreset { Name = "spectrum-bars", Title = "Spectrum bars", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "retro-vhs", Title = "VHS tracking", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-embers", Title = "Rising embers", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "oscilloscope", Title = "Oscilloscope", Source = VisualiserPresetSource.BuiltIn },
        ]);
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Room" });
        _dialogs.ShowConfirmationAsync(Arg.Any<string>(), Arg.Do<Func<Task>>(confirm => _confirm = confirm), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.CompletedTask);

        Services.AddSingleton<IVisualisationPlaylistService>(_playlists);
        Services.AddSingleton(_presets);
        Services.AddSingleton(_venues);

        _media.ReadAllByTypesAsync(Arg.Any<MediaType[]>()).Returns(new List<Media> { _waves });
        _media.ReadAsync(_waves.Id).Returns(_waves);
        // Rows by id in one read, as the library answers it: an id with no row is simply absent.
        _media.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(call => (IReadOnlyList<Media>)[.. call.Arg<IEnumerable<Guid>>().Where(id => id == _waves.Id).Select(_ => _waves)]);
        _uploader.ExtensionsFor(Arg.Any<IReadOnlyList<MediaType>>()).Returns([]);
        _backdrops.DirectUrlForAsync(_waves, Arg.Any<CancellationToken>()).Returns("http://host:5251/media/backdrops/abc");
        Services.AddSingleton(_uploader);
        Services.AddSingleton(_backdrops);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _database.Dispose();
        base.Dispose(disposing);
    }

    private async Task<VisualisationPlaylist> StoredAsync() => (await _playlists.ReadAllWithEntriesAsync()).Single();

    [Fact]
    public async Task AddPlaylist_SavesOneAndOpensIt()
    {
        var cut = Render<VisualizationsManagerPage>();

        cut.Find("#visualization-add-playlist").Click();

        var stored = await StoredAsync();
        Assert.Equal("New playlist", stored.Name);
        cut.WaitForAssertion(() => Assert.Equal("New playlist", cut.Find("#visualization-playlist-name").GetAttribute("value")));
    }

    /// <summary>The preset is chosen in the editor the new entry opens in, not beside the button.</summary>
    [Fact]
    public async Task AddEntry_OffersNoPickerOfItsOwn_AndStartsOnTheFirstPreset()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        Assert.Empty(cut.FindAll("#visualization-add-preset"));
        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        var first = _presets.ReadAll()[0];
        Assert.Equal((first.Name, first.Source), (entry.PresetName, entry.PresetSource));
        Assert.Equal(VisualizationLookEditor.PresetKey(first.Source, first.Name), cut.Find("#visualization-preset").GetAttribute("value"));
    }

    [Fact]
    public async Task AddEntry_ThenTheEditor_SavesThePresetPicked()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-preset").Change("0:_Mig_049");
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        Assert.Equal(("_Mig_049", VisualiserPresetSource.Bundled), (entry.PresetName, entry.PresetSource));
        cut.WaitForAssertion(() => Assert.Contains("_Mig_049", cut.Find(".kh-visualizations__entries").TextContent));
    }

    [Fact]
    public async Task AnImportedPreset_CanBeAdded()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-preset").Change("1:My Swirl");
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        Assert.Equal(("My Swirl", VisualiserPresetSource.Imported), (entry.PresetName, entry.PresetSource));
    }

    /// <summary>One setting per test, each saved on its own, so one slider's value is never carried
    /// to the database by another's save.</summary>
    [Theory]
    [InlineData("#visualization-brightness", "150")]
    [InlineData("#visualization-saturation", "40")]
    [InlineData("#visualization-sensitivity", "220")]
    public async Task LettingGoOfASlider_ThenSave_SavesItOnTheEntry(string slider, string value)
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();

        cut.Find(slider).Change(value);
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        var saved = slider switch
        {
            "#visualization-brightness" => entry.Brightness,
            "#visualization-saturation" => entry.Saturation,
            _ => entry.Sensitivity,
        };
        Assert.Equal(int.Parse(value), saved);
    }

    [Fact]
    public void ThePresetSelect_ListsTheBuiltInsFirstByTitle()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();

        var groups = cut.FindAll("#visualization-preset optgroup");

        Assert.Equal(["Built-in", "Ambient", "Retro", "MilkDrop presets", "Imported"], groups.Select(g => g.GetAttribute("label")));
        Assert.Equal(["Spectrum bars", "Oscilloscope"], groups[0].QuerySelectorAll("option").Select(o => o.TextContent));
        Assert.Equal(["2:spectrum-bars", "2:oscilloscope"], groups[0].QuerySelectorAll("option").Select(o => o.GetAttribute("value")));
        Assert.Equal(["Rising embers"], groups[1].QuerySelectorAll("option").Select(o => o.TextContent));
        Assert.Equal(["2:ambient-embers"], groups[1].QuerySelectorAll("option").Select(o => o.GetAttribute("value")));
        Assert.Equal(["VHS tracking"], groups[2].QuerySelectorAll("option").Select(o => o.TextContent));
        Assert.Equal(["2:retro-vhs"], groups[2].QuerySelectorAll("option").Select(o => o.GetAttribute("value")));
    }

    /// <summary>A retro effect has no bars either, and its classic palette is its own look.</summary>
    [Fact]
    public async Task ARetroEffect_OffersAPaletteButNoBarCount()
    {
        var cut = await WithBuiltInAsync("retro-vhs");

        Assert.Empty(cut.FindAll("#visualization-bars"));
        Assert.Contains("effect's own colors", cut.Find($"#visualization-palette option[value={VisualiserColorScheme.Classic}]").TextContent);

        cut.Find("#visualization-palette").Change("Single");
        cut.Find("#visualization-save").Click();
        Assert.Equal(VisualiserColorScheme.Single, Assert.Single((await StoredAsync()).Entries).ColorScheme);
    }

    [Fact]
    public async Task ThePreview_IsToldToDrawARetroEffect()
    {
        await WithBuiltInAsync("retro-vhs");

        Assert.Contains(JSInterop.Invocations, call =>
            call.Identifier == "khVisualizerPreview.show" && call.Arguments[1]!.ToString()!.Contains("builtIn = retro-vhs"));
    }

    /// <summary>A scene has no bars, and its classic palette is a mix of colors, not a meter's.</summary>
    [Fact]
    public async Task AnAmbientScene_OffersAPaletteButNoBarCount()
    {
        var cut = await WithBuiltInAsync("ambient-embers");

        Assert.Empty(cut.FindAll("#visualization-bars"));
        var classic = cut.Find($"#visualization-palette option[value={VisualiserColorScheme.Classic}]").TextContent;
        Assert.Contains("mix of colors", classic);

        cut.Find("#visualization-palette").Change("Theme");
        cut.Find("#visualization-save").Click();
        Assert.Equal(VisualiserColorScheme.Theme, Assert.Single((await StoredAsync()).Entries).ColorScheme);
    }

    [Fact]
    public async Task AnAnalyzer_KeepsItsGreenToRedWording()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");

        Assert.Contains("green to red", cut.Find($"#visualization-palette option[value={VisualiserColorScheme.Classic}]").TextContent);
    }

    [Fact]
    public async Task ThePreview_IsToldToDrawAnAmbientScene()
    {
        await WithBuiltInAsync("ambient-embers");

        Assert.Contains(JSInterop.Invocations, call =>
            call.Identifier == "khVisualizerPreview.show" && call.Arguments[1]!.ToString()!.Contains("builtIn = ambient-embers"));
    }

    /// <summary>A built-in starts respecting the venue's theme, and the host can turn that off.</summary>
    [Fact]
    public async Task ABuiltIn_RespectsTheVenueTheme_UntilUnticked()
    {
        var cut = await WithBuiltInAsync("ambient-nebula");
        Assert.True(cut.Find("#visualization-respects-theme").HasAttribute("checked"));

        cut.Find("#visualization-respects-theme").Change(false);
        cut.Find("#visualization-save").Click();

        Assert.False(Assert.Single((await StoredAsync()).Entries).RespectsVenueTheme);
    }

    /// <summary>The preview draws a respecting built-in in the selected venue's theme, as the screen will.</summary>
    [Fact]
    public async Task ThePreview_ABuiltInRespectingAThemedVenue_DrawsInItsColors()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { ThemePrimaryColor = "#111111", ThemeHighlightColor = "#222222", ThemeShadowColor = "#444444" },
        });

        await WithBuiltInAsync("ambient-nebula");

        Assert.Equal(["#111111", "#222222", "#444444"], LastPreviewPalette());
    }

    [Fact]
    public async Task ThePreview_ABuiltInNotRespectingTheTheme_DrawsInItsOwnColors()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { ThemePrimaryColor = "#111111" },
        });
        var cut = await WithBuiltInAsync("ambient-nebula");

        cut.Find("#visualization-respects-theme").Change(false);

        Assert.Null(LastPreviewPalette());
    }

    /// <summary>A MilkDrop preset has no palette to replace, so even one left respecting the theme draws as it is.</summary>
    [Fact]
    public async Task ThePreview_AMilkDropPresetAtAThemedVenue_DrawsAsItIs()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { ThemePrimaryColor = "#111111" },
        });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();

        cut.Find("#visualization-preset").Change("0:_Mig_049");
        cut.Find("#visualization-save").Click();

        Assert.True(Assert.Single((await StoredAsync()).Entries).RespectsVenueTheme);
        Assert.Null(LastPreviewPalette());
    }

    private IReadOnlyList<string>? LastPreviewPalette()
    {
        var message = JSInterop.Invocations.Last(call => call.Identifier == "khVisualizerPreview.show").Arguments[1]!;
        return (IReadOnlyList<string>?)message.GetType().GetProperty("venuePalette")!.GetValue(message);
    }

    private async Task<IRenderedComponent<VisualizationsManagerPage>> WithBuiltInAsync(string name)
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-preset").Change($"2:{name}");
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        Assert.Equal((VisualiserPresetSource.BuiltIn, name), (entry.PresetSource, entry.PresetName));
        return cut;
    }

    [Fact]
    public async Task ABuiltIn_IsListedByItsTitle()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");

        cut.WaitForAssertion(() => Assert.Contains("Spectrum bars", cut.Find(".kh-visualizations__entries").TextContent));
    }

    [Fact]
    public async Task ABarCount_IsSavedOnTheEntry()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");

        cut.Find("#visualization-bars").Change("64");
        cut.Find("#visualization-save").Click();

        Assert.Equal(64, Assert.Single((await StoredAsync()).Entries).BarCount);
    }

    [Fact]
    public async Task APalette_IsSavedOnTheEntry()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");

        cut.Find("#visualization-palette").Change("Theme");
        cut.Find("#visualization-save").Click();

        Assert.Equal(VisualiserColorScheme.Theme, Assert.Single((await StoredAsync()).Entries).ColorScheme);
    }

    [Fact]
    public async Task OneColor_OffersAPickerAndSavesWhatIsPicked()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");
        Assert.Empty(cut.FindAll("#visualization-color"));

        cut.Find("#visualization-palette").Change("Single");
        cut.Find("#visualization-color").Change("#ff0000");
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        Assert.Equal((VisualiserColorScheme.Single, "#ff0000"), (entry.ColorScheme, entry.Color));
    }

    /// <summary>A bar count means nothing to a line or to a preset, so neither offers one.</summary>
    [Fact]
    public async Task OnlyBarStylesOfferABarCount_AndOnlyBuiltInsAPalette()
    {
        var cut = await WithBuiltInAsync("oscilloscope");
        Assert.Empty(cut.FindAll("#visualization-bars"));
        Assert.Single(cut.FindAll("#visualization-palette"));

        cut.Find("#visualization-preset").Change("0:_Mig_049");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#visualization-palette")));
    }

    [Fact]
    public async Task ThePreview_IsToldToDrawTheBuiltInWithItsStyle()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");

        cut.Find("#visualization-bars").Change("16");

        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, call =>
            call.Identifier == "khVisualizerPreview.show"
            && call.Arguments[1]!.ToString()!.Contains("builtIn = spectrum-bars")
            && call.Arguments[1]!.ToString()!.Contains("barCount = 16")
            && call.Arguments[1]!.ToString()!.Contains("presetName = ,")));
    }

    /// <summary>A slider being dragged moves the preview, not the draft or the database.</summary>
    [Fact]
    public async Task DraggingASlider_MovesOnlyThePreview()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-save").Click();

        cut.Find("#visualization-brightness").Input("60");

        Assert.Equal(100, Assert.Single((await StoredAsync()).Entries).Brightness);
        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, call =>
            call.Identifier == "khVisualizerPreview.show" && call.Arguments[1]!.ToString()!.Contains("brightness = 60")));
    }

    [Fact]
    public async Task Shuffle_IsSavedOnThePlaylist()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-shuffle").Change(true);
        cut.Find("#visualization-save").Click();

        Assert.True((await StoredAsync()).Shuffle);
    }

    [Fact]
    public async Task Renaming_IsSavedOnThePlaylist()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-playlist-name").Input("Late show");
        cut.Find("#visualization-save").Click();

        Assert.Equal("Late show", (await StoredAsync()).Name);
    }

    [Fact]
    public async Task RemovingAnEntry_SavesTheShorterList()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-preset").Change("0:_Mig_049");

        cut.FindAll(".kh-visualizations__remove-entry")[0].Click();
        cut.Find("#visualization-save").Click();

        Assert.Equal(["_Mig_049"], (await StoredAsync()).Entries.Select(e => e.PresetName));
    }

    [Fact]
    public async Task DeletingAPlaylist_OnceConfirmed_RemovesIt()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find(".kh-visualizations__delete-playlist").Click();
        Assert.Single(await _playlists.ReadAllWithEntriesAsync());

        await cut.InvokeAsync(_confirm!);

        Assert.Empty(await _playlists.ReadAllWithEntriesAsync());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".kh-visualizations__playlist")));
    }

    /// <summary>The app ships this row; the page offers no way to remove it, matching how a
    /// built-in theme's Delete is disabled rather than hidden.</summary>
    [Fact]
    public async Task TheDefaultPlaylist_HasItsDeleteButtonDisabledWithATooltip()
    {
        await _playlists.CreateAsync(new VisualisationPlaylist { Id = VisualisationPlaylist.DefaultId, Name = "Default Visualizations" });
        var cut = Render<VisualizationsManagerPage>();

        var row = Assert.Single(cut.FindAll(".kh-visualizations__playlist"), r => r.TextContent.Contains("Default Visualizations"));
        var deleteButton = row.QuerySelector(".kh-visualizations__delete-playlist")!;

        Assert.True(deleteButton.HasAttribute("disabled"));
        Assert.Contains("cannot be deleted", deleteButton.GetAttribute("title"));

        deleteButton.Click();
        Assert.Single(await _playlists.ReadAllWithEntriesAsync());
    }

    [Fact]
    public async Task ThePlaylistTheVenueUses_IsMarkedInUse()
    {
        var used = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Party" });
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Room", Settings = new() { VisualisationPlaylistId = used.Id } });

        var cut = Render<VisualizationsManagerPage>();

        var row = Assert.Single(cut.FindAll(".kh-visualizations__playlist"), r => r.QuerySelector(".kh-badge") is not null);
        Assert.Contains("Night", row.TextContent);
    }

    [Fact]
    public async Task ImportingAFile_HandsItToThePresetStore()
    {
        _presets.ImportAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(new VisualiserPresetImport { Preset = new VisualiserPreset { Name = "Fresh", Source = VisualiserPresetSource.Imported } });
        var cut = Render<VisualizationsManagerPage>();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("""{"baseVals":{}}""", "Fresh.json"));

        await _presets.Received(1).ImportAsync("Fresh.json", Arg.Any<Stream>(), Arg.Any<CancellationToken>());
        _flash.Received(1).Show("Imported the preset Fresh.", FlashType.Success);
    }

    [Fact]
    public void ARefusedImport_SaysWhy()
    {
        _presets.ImportAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(new VisualiserPresetImport { Error = "That is not a butterchurn preset." });
        var cut = Render<VisualizationsManagerPage>();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("nope", "Bad.milk"));

        _flash.Received(1).Show("Bad.milk: That is not a butterchurn preset.", FlashType.Warning);
    }

    /// <summary>A new entry switched to a video, with its row picked in the picker that takes the
    /// preset select's place.</summary>
    private async Task<IRenderedComponent<VisualizationsManagerPage>> WithVideoAsync()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();
        cut.Find("#visualization-preset").Change(VisualizationLookEditor.VideoKey);

        cut.Find(".kh-visualization-look__video .kh-combobox__input").Focus();
        cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == "Waves").Click();
        cut.Find("#visualization-save").Click();

        cut.WaitForAssertion(() => Assert.Equal(_waves.Id, Assert.Single(StoredAsync().GetAwaiter().GetResult().Entries).VideoMediaId));
        return cut;
    }

    [Fact]
    public async Task ChoosingAVideo_SavesTheRowWithNoPresetName()
    {
        await WithVideoAsync();

        var entry = Assert.Single((await StoredAsync()).Entries);
        Assert.Equal((VisualiserPresetSource.Video, _waves.Id, ""), (entry.PresetSource, entry.VideoMediaId, entry.PresetName));
    }

    [Fact]
    public async Task ChoosingAVideo_SelectsTheVideoChoice()
    {
        var cut = await WithVideoAsync();

        Assert.Equal(VisualizationLookEditor.VideoKey, cut.Find("#visualization-preset").GetAttribute("value"));
        Assert.Empty(cut.FindAll("#visualization-preset option[value=\"3:\"] ~ option[value=\"3:\"]"));
    }

    [Fact]
    public async Task SwitchingFromAVideoToAPreset_ClearsTheVideo()
    {
        var cut = await WithVideoAsync();

        cut.Find("#visualization-preset").Change("0:_Mig_049");
        cut.Find("#visualization-save").Click();

        var entry = Assert.Single((await StoredAsync()).Entries);
        Assert.Equal((VisualiserPresetSource.Bundled, "_Mig_049", (Guid?)null), (entry.PresetSource, entry.PresetName, entry.VideoMediaId));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".kh-visualization-look__video")));
    }

    /// <summary>A video plays as it is: nothing about bars, palette or the music applies.</summary>
    [Fact]
    public async Task AVideoEntry_OffersBrightnessAndColorOnly()
    {
        var cut = await WithBuiltInAsync("spectrum-bars");

        cut.Find("#visualization-preset").Change(VisualizationLookEditor.VideoKey);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".kh-visualization-look__video")));
        Assert.Empty(cut.FindAll("#visualization-bars"));
        Assert.Empty(cut.FindAll("#visualization-palette"));
        Assert.Empty(cut.FindAll("#visualization-sensitivity"));
        Assert.Single(cut.FindAll("#visualization-brightness"));
        Assert.Single(cut.FindAll("#visualization-saturation"));
    }

    [Fact]
    public async Task AVideoEntry_OffersToBrowseForAVideoFile()
    {
        _uploader.ExtensionsFor(Arg.Is<IReadOnlyList<MediaType>>(types => types.SequenceEqual(new[] { MediaType.Video })))
            .Returns([".mp4"]);
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-add-entry").Click();

        cut.Find("#visualization-preset").Change(VisualizationLookEditor.VideoKey);

        cut.WaitForAssertion(() => Assert.Equal(".mp4", cut.Find("#visualization-video-browse").GetAttribute("accept")));
    }

    [Fact]
    public async Task AVideoTheScreenPlaysAsItIs_IsSentToThePreview_WithNoNote()
    {
        var cut = await WithVideoAsync();

        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, call =>
            call.Identifier == "khVisualizerPreview.show"
            && call.Arguments[1]!.ToString()!.Contains("videoUrl = http://host:5251/media/backdrops/abc,")));
        Assert.Empty(cut.FindAll(".kh-visualization-look__video-note"));
    }

    [Fact]
    public async Task AVideoNeedingAnEncode_SaysThePreviewCannotPlayIt_AndSendsNoVideo()
    {
        _backdrops.DirectUrlForAsync(_waves, Arg.Any<CancellationToken>()).Returns((string?)null);

        var cut = await WithVideoAsync();

        cut.WaitForAssertion(() => Assert.Contains("MP4 (H.264)", cut.Find(".kh-visualization-look__video + .kh-note").TextContent));
        Assert.DoesNotContain(JSInterop.Invocations, call =>
            call.Identifier == "khVisualizerPreview.show" && call.Arguments[1]!.ToString()!.Contains("videoUrl = http"));
    }

    [Fact]
    public async Task AVideoEntry_IsListedByTheVideosTitle_WithoutASensitivity()
    {
        var playlist = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.ReplaceEntriesAsync(playlist.Id, [new VisualisationEntry { PresetSource = VisualiserPresetSource.Video, VideoMediaId = _waves.Id }]);

        var cut = Render<VisualizationsManagerPage>();

        Assert.Equal("Waves", cut.Find(".kh-visualizations__entry-name").TextContent);
        Assert.DoesNotContain("Sensitivity", cut.Find(".kh-visualizations__entry-look").TextContent);
    }

    [Fact]
    public async Task AVideoEntryWhoseRowIsGone_IsListedAsNotFound()
    {
        var playlist = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.ReplaceEntriesAsync(playlist.Id, [new VisualisationEntry { PresetSource = VisualiserPresetSource.Video, VideoMediaId = Guid.NewGuid() }]);

        var cut = Render<VisualizationsManagerPage>();

        Assert.Equal("Video not found", cut.Find(".kh-visualizations__entry-name").TextContent);
    }

    /// <summary>One read for every video the lists name, not one per video.</summary>
    [Fact]
    public async Task TheListsVideos_AreReadTogether()
    {
        var gone = Guid.NewGuid();
        var playlist = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.ReplaceEntriesAsync(playlist.Id,
        [
            new VisualisationEntry { PresetSource = VisualiserPresetSource.Video, VideoMediaId = _waves.Id },
            new VisualisationEntry { PresetSource = VisualiserPresetSource.Video, VideoMediaId = gone },
        ]);

        var cut = Render<VisualizationsManagerPage>();

        Assert.Equal(["Waves", "Video not found"], cut.FindAll(".kh-visualizations__entry-name").Select(n => n.TextContent));
        await _media.Received().ReadManyAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.Contains(_waves.Id) && ids.Contains(gone)));
        await _media.DidNotReceive().ReadAsync(gone);
    }

    // --- held until Save ---

    private const string Elsewhere = "http://localhost/settings/media-manager";

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private Task<VisualisationPlaylist> StoredAsync(Guid id) => _playlists.ReadAllWithEntriesAsync()
        .ContinueWith(all => all.Result.Single(p => p.Id == id));

    private static bool IsDisabled(IRenderedComponent<VisualizationsManagerPage> cut, string selector)
        => cut.Find(selector).HasAttribute("disabled");

    /// <summary>Runs the answer the unsaved-changes dialog was handed, as the host clicking it would.</summary>
    private Task AnswerAsync(IRenderedComponent<VisualizationsManagerPage> cut, bool save)
    {
        var call = _dialogs.ReceivedCalls().Last(c => c.GetMethodInfo().Name == nameof(IDialogService.ShowUnsavedChangesAsync));
        return cut.InvokeAsync((Func<Task>)call.GetArguments()[save ? 0 : 1]!);
    }

    private Task AskedAsync(int times) => _dialogs.Received(times).ShowUnsavedChangesAsync(
        Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<string?>(), Arg.Any<Action?>());

    [Fact]
    public async Task AnEdit_IsHeldUntilSave()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-playlist-name").Input("Late show");
        cut.Find("#visualization-shuffle").Change(true);
        cut.Find("#visualization-add-entry").Click();

        var stored = await StoredAsync();
        Assert.Equal(("New playlist", false), (stored.Name, stored.Shuffle));
        Assert.Empty(stored.Entries);
        Assert.Single(cut.FindAll(".kh-visualizations__unsaved"));
        Assert.False(IsDisabled(cut, "#visualization-save"));
    }

    [Fact]
    public void NothingEdited_LeavesSaveAndRevertOff()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        Assert.True(IsDisabled(cut, "#visualization-save"));
        Assert.True(IsDisabled(cut, "#visualization-revert"));
        Assert.Empty(cut.FindAll(".kh-visualizations__unsaved"));
    }

    /// <summary>Compared with what is stored, rather than tracking that a field was touched.</summary>
    [Fact]
    public void EditingBackToWhatIsStored_IsNotAChange()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-playlist-name").Input("Late show");
        cut.Find("#visualization-playlist-name").Input("New playlist");

        Assert.True(IsDisabled(cut, "#visualization-save"));
    }

    [Fact]
    public async Task Revert_PutsBackWhatIsStored()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();
        cut.Find("#visualization-shuffle").Change(true);
        cut.Find("#visualization-add-entry").Click();

        cut.Find("#visualization-revert").Click();

        Assert.False(cut.Find("#visualization-shuffle").HasAttribute("checked"));
        Assert.Empty(cut.FindAll(".kh-visualizations__entry"));
        Assert.True(IsDisabled(cut, "#visualization-save"));
        Assert.False((await StoredAsync()).Shuffle);
    }

    [Fact]
    public async Task ABlankName_CannotBeSaved()
    {
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-add-playlist").Click();

        cut.Find("#visualization-playlist-name").Input("   ");

        Assert.True(IsDisabled(cut, "#visualization-save"));
        Assert.Equal("New playlist", (await StoredAsync()).Name);
    }

    [Fact]
    public async Task SwitchingPlaylists_WithNoEdits_AsksNothing()
    {
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Party" });
        var cut = Render<VisualizationsManagerPage>();

        cut.FindAll(".kh-visualizations__playlist").Single(r => r.TextContent.Contains("Party")).Click();

        await AskedAsync(0);
        Assert.Equal("Party", cut.Find("#visualization-playlist-name").GetAttribute("value"));
    }

    [Fact]
    public async Task SwitchingPlaylists_WithEdits_AsksAndStaysUntilAnswered()
    {
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Party" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");

        cut.FindAll(".kh-visualizations__playlist").Single(r => r.TextContent.Contains("Party")).Click();

        await AskedAsync(1);
        Assert.Equal("Late show", cut.Find("#visualization-playlist-name").GetAttribute("value"));
    }

    [Fact]
    public async Task SwitchingPlaylists_Discarding_OpensTheOtherAndSavesNothing()
    {
        var night = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Party" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");
        cut.FindAll(".kh-visualizations__playlist").Single(r => r.TextContent.Contains("Party")).Click();

        await AnswerAsync(cut, save: false);

        Assert.Equal("Party", cut.Find("#visualization-playlist-name").GetAttribute("value"));
        Assert.Equal("Night", (await StoredAsync(night.Id)).Name);
    }

    [Fact]
    public async Task SwitchingPlaylists_Saving_WritesTheEditsThenOpensTheOther()
    {
        var night = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Party" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");
        cut.FindAll(".kh-visualizations__playlist").Single(r => r.TextContent.Contains("Party")).Click();

        await AnswerAsync(cut, save: true);

        Assert.Equal("Late show", (await StoredAsync(night.Id)).Name);
        cut.WaitForAssertion(() => Assert.Equal("Party", cut.Find("#visualization-playlist-name").GetAttribute("value")));
    }

    [Fact]
    public async Task AddingAPlaylist_WithEdits_AsksFirst()
    {
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");

        cut.Find("#visualization-add-playlist").Click();

        await AskedAsync(1);
        Assert.Single(await _playlists.ReadAllWithEntriesAsync());
    }

    [Fact]
    public async Task Leaving_WithEdits_HoldsTheNavigationAndAsks()
    {
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");

        await cut.InvokeAsync(() => Navigation.NavigateTo(Elsewhere));

        Assert.DoesNotContain("media-manager", Navigation.Uri);
        await AskedAsync(1);
    }

    [Fact]
    public async Task Leaving_Discarding_LeavesWithoutAskingAgain()
    {
        var night = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");
        await cut.InvokeAsync(() => Navigation.NavigateTo(Elsewhere));

        await AnswerAsync(cut, save: false);

        Assert.Equal(Elsewhere, Navigation.Uri);
        await AskedAsync(1);
        Assert.Equal("Night", (await StoredAsync(night.Id)).Name);
    }

    /// <summary>Another page saving a playlist, or this one importing a preset, re-reads the store;
    /// that must not wipe what the host has not saved yet.</summary>
    [Fact]
    public async Task AChangeElsewhere_KeepsTheUnsavedDraft()
    {
        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        var cut = Render<VisualizationsManagerPage>();
        cut.Find("#visualization-playlist-name").Input("Late show");

        await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Party" });

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".kh-visualizations__playlist").Count));
        Assert.Equal("Late show", cut.Find("#visualization-playlist-name").GetAttribute("value"));
        Assert.False(IsDisabled(cut, "#visualization-save"));
    }

    [Fact]
    public async Task AChangeElsewhere_WithNoEdits_ShowsTheStoredPlaylist()
    {
        var night = await _playlists.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        var cut = Render<VisualizationsManagerPage>();

        await _playlists.UpdateAsync(new VisualisationPlaylist { Id = night.Id, Name = "Renamed elsewhere" });

        cut.WaitForAssertion(() => Assert.Equal("Renamed elsewhere", cut.Find("#visualization-playlist-name").GetAttribute("value")));
    }
}
