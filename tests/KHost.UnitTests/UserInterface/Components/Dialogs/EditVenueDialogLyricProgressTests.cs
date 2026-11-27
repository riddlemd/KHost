using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The section picks what the lyric progress draws; where, how big and when is the
/// Screen layout section's, which writes the older placement settings back on save.</summary>
public class EditVenueDialogLyricProgressTests : BunitContext
{
    private const string ModeSelector = "#venue-lyric-progress";
    private const string PlacementNoteSelector = "#venue-lyric-progress-placement";
    private const string LayoutRow = "tr[data-item=LyricProgress]";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogLyricProgressTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        _mediaPools.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>())
            .Returns(new List<MediaPool>());
        _breakMusic.Providers.Returns(new List<IBreakMusicProvider>());

        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(_mediaPools);

        // The dialog reads the visualisation playlists as it opens; none is all these need.
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ReadAllWithEntriesAsync().Returns(new List<VisualisationPlaylist>());
        Services.AddSingleton(visualisations);

        // The dialog lists QR sources from the manifests; none here, but it has to resolve.
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);
    }

    /// <summary>A venue that never chose looks as it always did.</summary>
    [Fact]
    public void AVenueThatNeverChose_IsOffWithNoPlacementNote()
    {
        var cut = Render(new Venue.VenueSettings());

        Assert.Equal(nameof(LyricProgress.Off), cut.Find(ModeSelector).GetAttribute("value"));
        Assert.Empty(cut.FindAll(PlacementNoteSelector));
    }

    [Theory]
    [InlineData(LyricProgress.Outro)]
    [InlineData(LyricProgress.Bars)]
    public void On_PointsToTheScreenLayoutRatherThanPlacingItHere(LyricProgress mode)
    {
        var cut = Render(new Venue.VenueSettings { LyricProgress = mode });

        Assert.Contains("Screen layout", cut.Find(PlacementNoteSelector).TextContent);
        Assert.Empty(cut.FindAll("#venue-lyric-progress-position"));
        Assert.Empty(cut.FindAll("#venue-lyric-progress-size"));
    }

    /// <summary>The older position and size still reach the venue, mirrored from the layout.</summary>
    [Fact]
    public async Task ChoosingBarsAtTheTopLarge_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(ModeSelector).Change(nameof(LyricProgress.Bars));
        cut.Find($"{LayoutRow} select").Change(nameof(ScreenSlot.Top));
        cut.Find($"{LayoutRow} button[data-size={nameof(ScreenItemSize.Large)}]").Click();
        await cut.Find("form").SubmitAsync();

        Assert.NotNull(saved);
        Assert.Equal(
            (LyricProgress.Bars, LyricProgressPosition.Top, (LyricProgressSize?)LyricProgressSize.Large),
            (saved!.Settings.LyricProgress, saved.Settings.LyricProgressPosition, saved.Settings.LyricProgressSize));
        Assert.Equal(ScreenSlot.Top, saved.Settings.ScreenLayout!.Items.Single(i => i.Item == ScreenItem.LyricProgress).Slot);
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
