using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The lyric progress's placement stays hidden while it is off.</summary>
public class EditVenueDialogLyricProgressTests : BunitContext
{
    private const string ModeSelector = "#venue-lyric-progress";
    private const string PositionSelector = "#venue-lyric-progress-position";
    private const string SizeSelector = "#venue-lyric-progress-size";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueDialogLyricProgressTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();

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
    public void AVenueThatNeverChose_IsOffWithNoPlacement()
    {
        var cut = Render(new Venue.VenueSettings());

        Assert.Equal(nameof(LyricProgress.Off), cut.Find(ModeSelector).GetAttribute("value"));
        Assert.Empty(cut.FindAll(PositionSelector));
        Assert.Empty(cut.FindAll(SizeSelector));
    }

    [Theory]
    [InlineData(LyricProgress.Outro)]
    [InlineData(LyricProgress.Bars)]
    public void On_ShowsPositionAndSize(LyricProgress mode)
    {
        var cut = Render(new Venue.VenueSettings { LyricProgress = mode });

        Assert.Single(cut.FindAll(PositionSelector));
        Assert.Equal(nameof(LyricProgressSize.Medium), cut.Find(SizeSelector).GetAttribute("value"));
    }

    [Fact]
    public async Task ChoosingBarsAtTheTopLarge_ReachesTheSavedVenue()
    {
        Venue? saved = null;
        var cut = Render(new Venue.VenueSettings(), venue => saved = venue);

        cut.Find(ModeSelector).Change(nameof(LyricProgress.Bars));
        cut.Find(PositionSelector).Change(nameof(LyricProgressPosition.Top));
        cut.Find(SizeSelector).Change(nameof(LyricProgressSize.Large));
        await cut.Find("form").SubmitAsync();

        Assert.NotNull(saved);
        Assert.Equal(
            (LyricProgress.Bars, LyricProgressPosition.Top, (LyricProgressSize?)LyricProgressSize.Large),
            (saved!.Settings.LyricProgress, saved.Settings.LyricProgressPosition, saved.Settings.LyricProgressSize));
    }

    private IRenderedComponent<EditVenueDialog> Render(Venue.VenueSettings settings, Action<Venue>? onSave = null)
        => Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = settings })
            .Add(p => p.OnSave, venue => onSave?.Invoke(venue)));
}
