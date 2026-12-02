using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The dialog owns the draft's lifetime: however it goes, the screen goes back to the
/// venue's saved layout.</summary>
public class EditVenueDialogScreenLayoutTests : BunitContext
{
    private const string DraftToggle = "#venue-screen-layout-draft";

    private readonly IScreenLayoutDraftService _drafts;
    private readonly IFlashService _flash;

    public EditVenueDialogScreenLayoutTests()
    {
        _flash = this.AddKHostTestDefaults().Flash;

        Services.AddAppSettings();
        _drafts = Services.AddScreenLayoutDrafts();

        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>()).Returns(new List<MediaPool>());
        var breakMusic = Substitute.For<IBreakMusicService>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider>());
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ReadAllWithEntriesAsync().Returns(new List<VisualisationPlaylist>());
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);

        Services.AddSingleton(breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualisations);
        Services.AddSingleton(plugins);
    }

    [Fact]
    public void ShowingTheDraft_NamesTheVenueBeingEdited()
    {
        var venue = new Venue { Name = "The Lounge" };
        var cut = Render(venue);

        cut.Find(DraftToggle).Change(true);

        _drafts.Received(1).ShowAsync(venue.Id, Arg.Any<ScreenLayout>());
    }

    [Fact]
    public void Cancel_TakesTheDraftDown()
    {
        var cut = Render(new Venue { Name = "The Lounge" });
        cut.Find(DraftToggle).Change(true);

        cut.Find(".kh-venue-edit-dialog__cancel-btn").Click();

        _drafts.Received(1).ClearAsync();
    }

    /// <summary>The header's X closes the dialog without going through Cancel's button.</summary>
    [Fact]
    public void TheCloseButton_TakesTheDraftDown()
    {
        var closed = false;
        var cut = Render(new Venue { Name = "The Lounge" }, onClose: () => closed = true);
        cut.Find(DraftToggle).Change(true);

        cut.Find(".kh-dialog__close-btn").Click();

        Assert.True(closed);
        _drafts.Received(1).ClearAsync();
    }

    /// <summary>Saved first, so the screen goes from the draft straight to the same layout saved.</summary>
    [Fact]
    public void Save_KeepsTheLayout_ThenTakesTheDraftDown()
    {
        Venue? saved = null;
        var clearedBeforeSave = false;
        var venue = new Venue { Name = "The Lounge" };
        var cut = Render(venue, onSave: v =>
        {
            clearedBeforeSave = _drafts.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IScreenLayoutDraftService.ClearAsync));
            saved = v;
        });
        cut.Find(DraftToggle).Change(true);
        cut.Find("tr[data-item=VenueLogo] select").Change(nameof(ScreenSlot.Top));

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        cut.WaitForAssertion(() => Assert.NotNull(saved));
        Assert.Equal(ScreenSlot.Top, saved!.Settings.ScreenLayout!.Find(ScreenItem.VenueLogo).Slot);
        Assert.False(clearedBeforeSave);
        _drafts.Received(1).ClearAsync();
    }

    /// <summary>A name another venue has: the host corrects it in the dialog, which keeps every
    /// other edit and the draft on the screen.</summary>
    [Fact]
    public void ARefusedSave_SaysWhyAndKeepsTheDraft()
    {
        var cut = Render(new Venue { Name = "The Lounge" }, onSave: _ => throw new KHostException(
            "There is already a venue called “The Alley”.", "Pick a name no other venue uses.", "KH-VENUE-NAME-TAKEN"));
        cut.Find(DraftToggle).Change(true);

        cut.Find(".kh-venue-edit-dialog__save-btn").Click();

        cut.WaitForAssertion(() => _flash.Received(1).Show("There is already a venue called “The Alley”.", FlashType.Warning));
        _drafts.DidNotReceive().ClearAsync();
    }

    /// <summary>Torn down without a close (the host's dialog stack cleared), the draft still goes.</summary>
    [Fact]
    public async Task Disposing_TakesTheDraftDown()
    {
        var cut = Render(new Venue { Name = "The Lounge" });
        cut.Find(DraftToggle).Change(true);

        await DisposeComponentsAsync();

        await _drafts.Received(1).ClearAsync();
    }

    /// <summary>A dialog that never showed a draft leaves another one's alone.</summary>
    [Fact]
    public void Cancel_WithNoDraftShown_ClearsNothing()
    {
        var cut = Render(new Venue { Name = "The Lounge" });

        cut.Find(".kh-venue-edit-dialog__cancel-btn").Click();

        _drafts.DidNotReceive().ClearAsync();
    }

    [Fact]
    public void AddingAVenue_OffersNoDraft()
    {
        var cut = Render(venue: null);

        Assert.True(cut.Find(DraftToggle).HasAttribute("disabled"));
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue? venue, Action<Venue>? onSave = null, Action? onClose = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, venue)
            .Add(p => p.OnSave, v => onSave?.Invoke(v))
            .Add(p => p.OnClose, () => onClose?.Invoke()));
}
