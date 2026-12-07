using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc (and a click outside, which clicks the same target) in Edit Venue: every edit asks
/// before it is thrown away, whichever control made it. Each case makes one edit through the real
/// control, then clicks the hidden [data-kh-escape] button as shortcuts.js does.</summary>
public class EditVenueDialogEscapeTests : BunitContext
{
    private readonly IDialogService _dialogs;
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly Media _card = new() { FilePath = "/karaoke/Images/card.png", Title = "Card", Type = MediaType.Image };
    private int _closed;

    public EditVenueDialogEscapeTests()
    {
        _dialogs = this.AddKHostTestDefaults(media: _media).Dialogs;

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();
        var breakMusic = Substitute.For<IBreakMusicService>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider>());
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists(new VisualisationPlaylist { Id = Guid.NewGuid(), Name = "Lava" });
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        var uploader = Substitute.For<IMediaUploader>();
        uploader.ExtensionsFor(Arg.Any<IEnumerable<MediaType>>()).Returns([".png"]);
        _media.ReadAllByTypesAsync(Arg.Any<MediaType[]>()).Returns(new List<Media> { _card });

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(uploader);
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualisations);
        Services.AddSingleton(plugins);
    }

    // --- nothing changed: Esc closes, whatever the venue holds ---

    [Fact]
    public void Escape_WithNothingChanged_Closes()
    {
        var cut = Render();

        PressEscape(cut);

        AssertClosedWithoutAsking();
    }

    [Fact]
    public void Escape_WithNothingChanged_OnAVenueShowingTheMarquee_Closes()
    {
        var cut = Render(new Venue.VenueSettings { ScreenLayout = ScreenLayoutWithMarquee() });

        PressEscape(cut);

        AssertClosedWithoutAsking();
    }

    [Fact]
    public void Escape_WithNothingChanged_OnANewVenue_Closes()
    {
        var cut = Render<EditVenueDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.OnClose, () => _closed++));

        PressEscape(cut);

        AssertClosedWithoutAsking();
    }

    // --- an Input* component's change ---

    [Fact]
    public void Escape_AfterAnInputSelectChange_Asks()
    {
        var cut = Render();
        cut.Find("#venue-lyric-progress").Change(cut.FindAll("#venue-lyric-progress option").Last().GetAttribute("value"));

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterTheNameChangeReachedDotNet_Asks()
    {
        var cut = Render();
        cut.Find(".kh-venue-settings__section--head input.kh-form-control").Change("The Lounge 2");

        PressEscape(cut);

        AssertAsked();
    }

    // --- controls that write the model without the form hearing ---

    [Fact]
    public void Escape_AfterAThemeColour_Asks()
    {
        var cut = Render();
        cut.Find("#venue-theme-primary").Change("#ff0000");

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAThemePreset_Asks()
    {
        var cut = Render();
        cut.Find("#venue-theme-preset").Change("pub");

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAScreenColour_Asks()
    {
        var cut = Render();
        cut.Find("#venue-colour-next-panel").Change("#123456");

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAMarqueeColour_Asks()
    {
        var cut = Render();
        cut.Find("#marquee-background").Change("#123456");

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAnUpNextPreset_Asks()
    {
        var cut = Render();
        cut.FindAll(".kh-venue-next-singer__preset").Last().Click();

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAScreenLayoutTemplate_Asks()
    {
        var cut = Render();
        cut.FindAll(".kh-screen-layout__template").First(b => b.GetAttribute("aria-pressed") == "false").Click();

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAScreenLayoutMargin_Asks()
    {
        var cut = Render();
        cut.Find("input[id^='venue-screen-margin-']").Input("7.5");

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAScreenLayoutPlace_Asks()
    {
        var cut = Render();
        var where = cut.FindAll(".kh-screen-layout__where").First();
        var other = where.QuerySelectorAll("option").Select(o => o.GetAttribute("value"))
            .First(v => v != where.GetAttribute("value"));
        where.Change(other);

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAPlaylistPick_Asks()
    {
        var cut = Render();
        cut.FindAll(".kh-combobox__input").Single(i => i.GetAttribute("placeholder") == "None: black under the words").Focus();
        cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == "Lava").Click();

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAPlaceholderImagePick_Asks()
    {
        var cut = Render();
        cut.Find(".kh-media-picker .kh-combobox__input").Focus();
        cut.FindAll(".kh-combobox__option").Single(o => o.TextContent.Trim() == "Card").Click();

        PressEscape(cut);

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterTheMarqueePinLabelTick_Asks()
    {
        var cut = Render(new Venue.VenueSettings { ScreenLayout = ScreenLayoutWithMarquee() });
        cut.Find("#venue-marquee-pin-label").Change(true);

        PressEscape(cut);

        AssertAsked();
    }

    private static ScreenLayout ScreenLayoutWithMarquee()
        => ScreenLayouts.Templates.First(t => ScreenLayouts.Find(t.Layout, ScreenItem.Marquee).Slot != ScreenSlot.Off).Layout.Clone();

    private static void PressEscape(IRenderedComponent<EditVenueDialog> cut)
        => cut.FindAll("[data-kh-escape]").Last().Click();

    private void AssertAsked()
    {
        _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(0, _closed);
    }

    private void AssertClosedWithoutAsking()
    {
        _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(1, _closed);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings? settings = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings ?? new Venue.VenueSettings() })
            .Add(p => p.OnClose, () => _closed++));
}
