using KHost.Abstractions.Models;
using System.Text.Json;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.VideoEncoding;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;

namespace KHost.UnitTests.UserInterface.Services;

public class AppSettingsServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-settings-{Guid.NewGuid():n}");
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();

    private AppSettingsService Service(params KeyValuePair<string, string?>[] config)
        => new(new ConfigurationBuilder().AddInMemoryCollection(config).Build(), _ffmpeg, _breakMusic, _directory);

    // --- switching back from the Test channel ---

    private JsonElement? DowngradeMarker()
    {
        using var overlay = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        return overlay.RootElement.TryGetProperty("Updates", out var updates)
            && updates.TryGetProperty(AppUpdateService.DowngradeName, out var marker)
                ? marker.Clone()
                : null;
    }

    /// <summary>Test to Stable asks the next check to go back to the latest stable release, even an older one.</summary>
    [Fact]
    public async Task SaveAsync_TestSwitchedToStable_AsksForTheStableRelease()
    {
        var service = Service(new KeyValuePair<string, string?>(AppUpdateService.ChannelKey, "Test"));

        await service.SaveAsync(service.Current with { UpdateChannel = UpdateChannel.Stable });

        Assert.True(DowngradeMarker()?.GetBoolean());
    }

    /// <summary>A Stable copy that was never on Test has nothing to go back from.</summary>
    [Fact]
    public async Task SaveAsync_StableLeftOnStable_AsksForNothing()
    {
        var service = Service();

        await service.SaveAsync(service.Current with { UpdateChannel = UpdateChannel.Stable });

        Assert.Null(DowngradeMarker());
    }

    [Fact]
    public async Task SaveAsync_SwitchedBackToTest_TakesTheRequestBack()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            $$"""{ "Updates": { "Channel": "Stable", "{{AppUpdateService.DowngradeName}}": true } }""");
        var service = Service(new KeyValuePair<string, string?>(AppUpdateService.ChannelKey, "Stable"));

        await service.SaveAsync(service.Current with { UpdateChannel = UpdateChannel.Test });

        Assert.Null(DowngradeMarker());
    }

    /// <summary>Saving anything else afterwards keeps the request until the check acts on it.</summary>
    [Fact]
    public async Task SaveAsync_AnotherSettingAfterTheSwitch_KeepsTheRequest()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            $$"""{ "Updates": { "Channel": "Stable", "{{AppUpdateService.DowngradeName}}": true } }""");
        var service = Service(new KeyValuePair<string, string?>(AppUpdateService.ChannelKey, "Stable"));

        await service.SaveAsync(service.Current with { SegmentSeconds = 4 });

        Assert.True(DowngradeMarker()?.GetBoolean());
    }

    [Fact]
    public async Task SaveAsync_WritesAConfigShapedOverlay()
    {
        var service = Service();

        var result = await service.SaveAsync(new AppSettings { SegmentSeconds = 4 });

        Assert.True(result.Saved);
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(4, overlay.RootElement.GetProperty("MediaStream").GetProperty("SegmentSeconds").GetInt32());
        Assert.Equal("00:00:05", overlay.RootElement.GetProperty("Playback").GetProperty("StopFadeDuration").GetString());
    }

    /// <summary>Before it is saved, the setting reads as what the room already hears, so the
    /// first save keeps it.</summary>
    [Fact]
    public void Current_NoBreakMusicModeSaved_ReadsTheActiveOne()
    {
        var active = Substitute.For<IBreakMusicProvider>();
        active.SourceName.Returns("JukeboxProvider");
        _breakMusic.ActiveProvider.Returns(active);

        Assert.Equal("JukeboxProvider", Service().Current.BreakMusicProvider);
    }

    [Fact]
    public void Current_ABreakMusicModeSaved_ReadsIt()
    {
        var active = Substitute.For<IBreakMusicProvider>();
        active.SourceName.Returns("LibraryBreakMusicProvider");
        _breakMusic.ActiveProvider.Returns(active);

        var service = Service(new KeyValuePair<string, string?>("BreakMusic:Provider", "JukeboxProvider"));

        Assert.Equal("JukeboxProvider", service.Current.BreakMusicProvider);
    }

    [Fact]
    public async Task SaveAsync_ANewBreakMusicMode_WritesItAndSwitchesToItNow()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { BreakMusicProvider = "JukeboxProvider" });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal("JukeboxProvider", overlay.RootElement.GetProperty("BreakMusic").GetProperty("Provider").GetString());
        await _breakMusic.Received(1).SetActiveProviderAsync("JukeboxProvider", Arg.Any<CancellationToken>());
    }

    /// <summary>Saving some other setting must not stop and restart what is already playing.</summary>
    [Fact]
    public async Task SaveAsync_TheSameBreakMusicMode_LeavesItPlaying()
    {
        var service = Service(new KeyValuePair<string, string?>("BreakMusic:Provider", "JukeboxProvider"));

        await service.SaveAsync(new AppSettings { BreakMusicProvider = "JukeboxProvider", SegmentSeconds = 3 });

        await _breakMusic.DidNotReceiveWithAnyArgs().SetActiveProviderAsync(default!, default);
    }

    /// <summary>The setup redirect reads Current on the very next request, before any file watcher
    /// could have fired — and on some filesystems none ever does.</summary>
    [Fact]
    public async Task SaveAsync_AppliesToCurrent_WithoutAFileWatcher()
    {
        Directory.CreateDirectory(_directory);
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(_directory, AppSettingsService.OverlayFileName), optional: true, reloadOnChange: false)
            .Build();
        var service = new AppSettingsService(configuration, _ffmpeg, _breakMusic, _directory);

        await service.SaveAsync(new AppSettings { LaunchScreenOnStartup = true });

        Assert.True(service.Current.LaunchScreenOnStartup);
    }

    /// <summary>On unless turned off: a host who never opens App Settings keeps getting fixes.</summary>
    [Fact]
    public void AutomaticUpdates_DefaultsToOn()
        => Assert.True(Service().Current.AutomaticUpdates);

    /// <summary>Read once, as KHost starts, before Velopack decides whether to install what it holds.</summary>
    [Fact]
    public async Task AutomaticUpdates_Changed_AsksForARestart()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { AutomaticUpdates = false });

        Assert.True(service.RestartRequired);
    }

    /// <summary>Off unless asked: a machine with one display would put the screen over the console.</summary>
    [Fact]
    public void LaunchScreenOnStartup_DefaultsToOff()
        => Assert.False(Service().Current.LaunchScreenOnStartup);

    [Fact]
    public async Task LaunchScreenOnStartup_RoundTripsThroughTheOverlay()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { LaunchScreenOnStartup = true });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));

        Assert.True(overlay.RootElement.GetProperty("LocalScreen").GetProperty("LaunchOnStartup").GetBoolean());
    }

    [Fact]
    public void LaunchScreenOnStartup_ReadsWhatTheOverlayHolds()
        => Assert.True(Service(new KeyValuePair<string, string?>("LocalScreen:LaunchOnStartup", "true")).Current.LaunchScreenOnStartup);

    /// <summary>Read once on start: toggling it opens no screen, so the page must flag a restart.</summary>
    [Fact]
    public async Task SaveAsync_ChangingTheStartupScreen_AsksForARestart()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { LaunchScreenOnStartup = true });

        Assert.True(service.RestartRequired);
    }

    [Fact]
    public async Task SaveAsync_LeavingTheStartupScreenAlone_AsksForNoRestart()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { SegmentSeconds = 4 });

        Assert.False(service.RestartRequired);
    }

    [Fact]
    public async Task BackingVocalVolume_DefaultsToFull_AndRoundTripsThroughTheOverlay()
    {
        var service = Service();

        // A familiar karaoke product's own default: the harmonies are part of the song the singer sings over.
        Assert.Equal(100, service.Current.BackingVocalVolume);

        await service.SaveAsync(new AppSettings { BackingVocalVolume = 60 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(60, overlay.RootElement.GetProperty("Playback").GetProperty("DefaultBackingVolume").GetInt32());
    }

    [Theory]
    [InlineData("240", 100)]
    [InlineData("-30", 0)]
    public async Task BackingVocalVolume_IsClampedOnReadAsWellAsOnSave(string stored, int expected)
    {
        var service = Service(new KeyValuePair<string, string?>("Playback:DefaultBackingVolume", stored));

        // A hand-edited overlay reaches ffmpeg as a volume multiplier, and nothing on the console
        // would undo a song mixed at 240%.
        Assert.Equal(expected, service.Current.BackingVocalVolume);

        await service.SaveAsync(new AppSettings { BackingVocalVolume = int.Parse(stored) });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(expected, overlay.RootElement.GetProperty("Playback").GetProperty("DefaultBackingVolume").GetInt32());
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("120", 120)]
    [InlineData("100", 90)]
    [InlineData("999", 300)]
    public void EstimatedWaitGapSeconds_DefaultsToOff_AndReadsAsTheNearestChoice(string? typed, int expected)
    {
        var service = typed is null ? Service() : Service(new KeyValuePair<string, string?>("Console:EstimatedWaitGapSeconds", typed));

        Assert.Equal(expected, service.Current.EstimatedWaitGapSeconds);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("4", 4)]
    [InlineData("25", 10)]
    [InlineData("-3", 0)]
    public async Task OutroStopSeconds_DefaultsToOff_ClampsToTheChoices_AndRoundTrips(string? typed, int expected)
    {
        var service = typed is null ? Service() : Service(new KeyValuePair<string, string?>("Playback:OutroStopSeconds", typed));

        Assert.Equal(expected, service.Current.OutroStopSeconds);

        await service.SaveAsync(new AppSettings { OutroStopSeconds = 7 });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(7, overlay.RootElement.GetProperty("Playback").GetProperty("OutroStopSeconds").GetInt32());
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(45, 30)]
    [InlineData(2.4, 2)]
    [InlineData(7.2, 8)]
    [InlineData(5, 5)]
    public async Task StopFadeSeconds_ReadsAndSavesAsTheNearestChoice(double typed, double expected)
    {
        var service = Service(new KeyValuePair<string, string?>(
            "Playback:StopFadeDuration", TimeSpan.FromSeconds(typed).ToString()));

        Assert.Equal(expected, service.Current.StopFadeSeconds);

        await service.SaveAsync(new AppSettings { StopFadeSeconds = typed });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(TimeSpan.FromSeconds(expected),
            TimeSpan.Parse(overlay.RootElement.GetProperty("Playback").GetProperty("StopFadeDuration").GetString()!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShowLyricsOffsetControl_SavesAndReadsBack(bool on)
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { ShowLyricsOffsetControl = on });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(on, overlay.RootElement.GetProperty("Console").GetProperty("ShowLyricsOffsetControl").GetBoolean());

        var reread = Service(new KeyValuePair<string, string?>("Console:ShowLyricsOffsetControl", on.ToString()));
        Assert.Equal(on, reread.Current.ShowLyricsOffsetControl);
    }

    [Fact]
    public void ShowLyricsOffsetControl_Unset_IsOff()
    {
        Assert.False(Service().Current.ShowLyricsOffsetControl);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseDialogsOnOutsideClick_SavesAndReadsBack(bool on)
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { CloseDialogsOnOutsideClick = on });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(on, overlay.RootElement.GetProperty("Interface").GetProperty("CloseDialogsOnOutsideClick").GetBoolean());

        var reread = Service(new KeyValuePair<string, string?>("Interface:CloseDialogsOnOutsideClick", on.ToString()));
        Assert.Equal(on, reread.Current.CloseDialogsOnOutsideClick);
    }

    [Fact]
    public void CloseDialogsOnOutsideClick_Unset_IsOff()
    {
        Assert.False(Service().Current.CloseDialogsOnOutsideClick);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(1.4, 1.5)]
    [InlineData(0.6, 0.5)]
    [InlineData(9, 5)]
    [InlineData(3, 3)]
    public async Task BreakMusicFadeSeconds_ReadsAndSavesAsTheNearestChoice(double typed, double expected)
    {
        var service = Service(new KeyValuePair<string, string?>(
            "BreakMusic:FadeDuration", TimeSpan.FromSeconds(typed).ToString()));

        Assert.Equal(expected, service.Current.BreakMusicFadeSeconds);

        await service.SaveAsync(new AppSettings { BreakMusicFadeSeconds = typed });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(TimeSpan.FromSeconds(expected),
            TimeSpan.Parse(overlay.RootElement.GetProperty("BreakMusic").GetProperty("FadeDuration").GetString()!));
    }

    [Fact]
    public void BreakMusicFadeSeconds_Unset_ReadsAsTheDefault()
    {
        Assert.Equal(1.5, Service().Current.BreakMusicFadeSeconds);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(20, 10)]
    [InlineData(4, 4)]
    public async Task SegmentSeconds_IsClampedOnReadAsWellAsOnSave(int typed, int expected)
    {
        var service = Service(new KeyValuePair<string, string?>("MediaStream:SegmentSeconds", typed.ToString()));

        Assert.Equal(expected, service.Current.SegmentSeconds);

        await service.SaveAsync(new AppSettings { SegmentSeconds = typed });
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(expected, overlay.RootElement.GetProperty("MediaStream").GetProperty("SegmentSeconds").GetInt32());
    }

    [Fact]
    public async Task LeadInGraceSeconds_DefaultsToOff_AndRoundTripsThroughTheOverlay()
    {
        var service = Service();

        Assert.Equal(0, service.Current.LeadInGraceSeconds);

        await service.SaveAsync(new AppSettings { LeadInGraceSeconds = 10 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(10, overlay.RootElement.GetProperty("Playback").GetProperty("LeadInGraceSeconds").GetInt32());
    }

    /// <summary>A hand-edited value the select does not offer would show as none of its choices.</summary>
    [Theory]
    [InlineData("5", 5)]
    [InlineData("7", 5)]
    [InlineData("60", 10)]
    [InlineData("-3", 0)]
    public void LeadInGraceSeconds_ReadsAsOneOfTheChoices(string stored, int expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("Playback:LeadInGraceSeconds", stored)).Current.LeadInGraceSeconds);

    [Fact]
    public async Task DynamicLeadIns_DefaultsToOffAtThreeSeconds_AndRoundTripsThroughTheOverlay()
    {
        var service = Service();

        Assert.False(service.Current.DynamicLeadIns);
        Assert.Equal(3, service.Current.DynamicLeadInPauseSeconds);

        await service.SaveAsync(new AppSettings { DynamicLeadIns = true, DynamicLeadInPauseSeconds = 2 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        var playback = overlay.RootElement.GetProperty("Playback");
        Assert.True(playback.GetProperty("DynamicLeadIns").GetBoolean());
        Assert.Equal(2, playback.GetProperty("DynamicLeadInPauseSeconds").GetInt32());
    }

    [Fact]
    public async Task ColorBlindFriendlyLyrics_DefaultsToOff_AndRoundTripsThroughTheOverlay()
    {
        Assert.False(Service().Current.ColorBlindFriendlyLyrics);

        await Service().SaveAsync(new AppSettings { ColorBlindFriendlyLyrics = true });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.True(overlay.RootElement.GetProperty("Playback").GetProperty("ColorBlindFriendlyLyrics").GetBoolean());
        Assert.True(Service(new KeyValuePair<string, string?>("Playback:ColorBlindFriendlyLyrics", "true")).Current.ColorBlindFriendlyLyrics);
    }

    /// <summary>A hand-edited value the select does not offer would show as none of its choices.</summary>
    [Theory]
    [InlineData("4", 4)]
    [InlineData("0", 1)]
    [InlineData("30", 5)]
    public void DynamicLeadInPauseSeconds_ReadsAsOneOfTheChoices(string stored, int expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("Playback:DynamicLeadInPauseSeconds", stored)).Current.DynamicLeadInPauseSeconds);

    [Fact]
    public async Task GraphicsScaleHeight_DefaultsToOff_AndRoundTripsThroughTheOverlay()
    {
        var service = Service();

        Assert.Equal(GraphicsScaling.Off, service.Current.GraphicsScaleHeight);

        await service.SaveAsync(new AppSettings { GraphicsScaleHeight = 1080 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(1080, overlay.RootElement.GetProperty("MediaStream").GetProperty("GraphicsScaleHeight").GetInt32());
    }

    [Fact]
    public async Task GraphicsScaleHeight_SavesOnlyAnOfferedHeight()
    {
        await Service().SaveAsync(new AppSettings { GraphicsScaleHeight = 900 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(720, overlay.RootElement.GetProperty("MediaStream").GetProperty("GraphicsScaleHeight").GetInt32());
    }

    /// <summary>A hand-edited height the select does not offer would show as none of its choices.</summary>
    [Theory]
    [InlineData("0", 0)]
    [InlineData("1080", 1080)]
    [InlineData("900", 720)]
    [InlineData("99999", 2160)]
    [InlineData("-1", 0)]
    public void GraphicsScaleHeight_ReadsAsOneOfTheChoices(string stored, int expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("MediaStream:GraphicsScaleHeight", stored)).Current.GraphicsScaleHeight);

    /// <summary>Saved where the stream service's options bind from, so the choice reaches the next song.</summary>
    [Theory]
    [InlineData(VideoEncoderPreference.Hardware)]
    [InlineData(VideoEncoderPreference.Software)]
    public async Task VideoEncoder_DefaultsToAuto_AndRoundTripsToTheStreamOptions(VideoEncoderPreference chosen)
    {
        var service = Service();
        Assert.Equal(VideoEncoderPreference.Auto, service.Current.VideoEncoder);

        await service.SaveAsync(new AppSettings { VideoEncoder = chosen });

        var saved = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(_directory, AppSettingsService.OverlayFileName))
            .Build();
        Assert.Equal(chosen, new AppSettingsService(saved, _ffmpeg, _breakMusic, _directory).Current.VideoEncoder);
        Assert.Equal(
            chosen,
            saved.GetSection(HlsMediaStreamService.ServiceOptions.SectionName).Get<HlsMediaStreamService.ServiceOptions>()!.Encoder);
    }

    [Theory]
    [InlineData("hardware", VideoEncoderPreference.Hardware)]
    [InlineData("Software", VideoEncoderPreference.Software)]
    [InlineData("gpu", VideoEncoderPreference.Auto)]
    [InlineData("7", VideoEncoderPreference.Auto)]
    [InlineData("", VideoEncoderPreference.Auto)]
    public void VideoEncoder_ReadsAnythingItCannotNameAsAuto(string stored, VideoEncoderPreference expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("MediaStream:Encoder", stored)).Current.VideoEncoder);

    [Fact]
    public async Task SongControlStyle_DefaultsToSliders_AndRoundTrips()
    {
        var service = Service();

        Assert.Equal(SongControlStyle.Sliders, service.Current.SongControlStyle);

        await service.SaveAsync(new AppSettings { SongControlStyle = SongControlStyle.Dials });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal("Dials", overlay.RootElement.GetProperty("Console").GetProperty("SongControlStyle").GetString());
    }

    [Theory]
    [InlineData("dials", SongControlStyle.Dials)]
    [InlineData("Sliders", SongControlStyle.Sliders)]
    [InlineData("knobs", SongControlStyle.Sliders)]
    [InlineData("", SongControlStyle.Sliders)]
    public void SongControlStyle_FallsBackToSliders_ForAnythingItCannotRead(string stored, SongControlStyle expected)
    {
        var service = Service(new KeyValuePair<string, string?>("Console:SongControlStyle", stored));

        // A hand-edited word naming no shape must not reach the console as a value with no case
        // to render it, which would leave the panel empty.
        Assert.Equal(expected, service.Current.SongControlStyle);
    }

    [Fact]
    public async Task NewVenueBackgrounds_DefaultsToBasic_AndRoundTripsThroughTheOverlay()
    {
        var service = Service();
        Assert.Equal(VenueBackgrounds.Basic, service.Current.NewVenueBackgrounds);

        await service.SaveAsync(new AppSettings { NewVenueBackgrounds = VenueBackgrounds.Advanced });

        Assert.Equal(VenueBackgrounds.Advanced, FromOverlay().Current.NewVenueBackgrounds);
    }

    [Theory]
    [InlineData("advanced", VenueBackgrounds.Advanced)]
    [InlineData("Basic", VenueBackgrounds.Basic)]
    [InlineData("fancy", VenueBackgrounds.Basic)]
    [InlineData("7", VenueBackgrounds.Basic)]
    [InlineData("", VenueBackgrounds.Basic)]
    public void NewVenueBackgrounds_ReadsAnythingItCannotNameAsBasic(string stored, VenueBackgrounds expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("Venues:NewVenueBackgrounds", stored)).Current.NewVenueBackgrounds);

    /// <summary>The wizard saves this before the host has opened App Settings, so it must not pin
    /// every other default into the overlay, nor lose what the overlay already holds.</summary>
    [Fact]
    public async Task SaveNewVenueBackgroundsAsync_WritesThatKeyAlone_KeepingTheRest()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            """{ "MediaStream": { "SegmentSeconds": 4 } }""");

        await Service().SaveNewVenueBackgroundsAsync(VenueBackgrounds.Advanced);

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(["MediaStream", "Venues"], overlay.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(4, overlay.RootElement.GetProperty("MediaStream").GetProperty("SegmentSeconds").GetInt32());
        Assert.Equal(VenueBackgrounds.Advanced, FromOverlay().Current.NewVenueBackgrounds);
    }

    /// <summary>The console header's one-click toggles save through these: a host who never opened
    /// App Settings must not have every default pinned by one click.</summary>
    [Fact]
    public async Task SaveColorBlindFriendlyLyricsAsync_WritesThatKeyAlone_KeepingTheRest()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            """{ "MediaStream": { "SegmentSeconds": 4 } }""");

        await Service().SaveColorBlindFriendlyLyricsAsync(true);

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(["MediaStream", "Playback"], overlay.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["ColorBlindFriendlyLyrics"], overlay.RootElement.GetProperty("Playback").EnumerateObject().Select(p => p.Name));
        Assert.True(FromOverlay().Current.ColorBlindFriendlyLyrics);
    }

    private async Task<JsonElement> PlaybackOverlayAsync()
    {
        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        return overlay.RootElement.GetProperty("Playback").Clone();
    }

    /// <summary>The dashboard toggle: on with no seconds ever chosen is 5 s, written as those two keys alone.</summary>
    [Fact]
    public async Task SaveOutroStopAsync_OnWithNothingChosen_IsFiveSeconds_AndWritesThoseKeysAlone()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            """{ "MediaStream": { "SegmentSeconds": 4 } }""");

        await Service().SaveOutroStopAsync(true);

        var playback = await PlaybackOverlayAsync();
        Assert.Equal(["OutroStopSeconds", "OutroStopLastSeconds"], playback.EnumerateObject().Select(p => p.Name));
        Assert.Equal(5, FromOverlay().Current.OutroStopSeconds);
        Assert.Equal(4, FromOverlay().Current.SegmentSeconds);
    }

    /// <summary>Off then on again brings back the seconds that were set, not the default.</summary>
    [Fact]
    public async Task SaveOutroStopAsync_OffThenOn_BringsBackTheSecondsThatWereSet()
    {
        await Service().SaveAsync(new AppSettings { OutroStopSeconds = 7 });

        await FromOverlay().SaveOutroStopAsync(false);
        Assert.Equal(0, FromOverlay().Current.OutroStopSeconds);
        Assert.Equal(7, FromOverlay().Current.OutroStopLastSeconds);

        await FromOverlay().SaveOutroStopAsync(true);
        Assert.Equal(7, FromOverlay().Current.OutroStopSeconds);
    }

    /// <summary>Seconds set before the toggle existed (no remembered value yet) are still what Off keeps.</summary>
    [Fact]
    public async Task SaveOutroStopAsync_Off_KeepsSecondsSetByHand()
    {
        var service = Service(new KeyValuePair<string, string?>("Playback:OutroStopSeconds", "3"));

        await service.SaveOutroStopAsync(false);

        var playback = await PlaybackOverlayAsync();
        Assert.Equal(0, playback.GetProperty("OutroStopSeconds").GetInt32());
        Assert.Equal(3, playback.GetProperty("OutroStopLastSeconds").GetInt32());
    }

    /// <summary>A remembered value of Off (hand-edited) can't make "on" mean Off.</summary>
    [Theory]
    [InlineData("0", 1)]
    [InlineData("99", 10)]
    public void OutroStopLastSeconds_ReadsAsOneOfTheOnChoices(string stored, int expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("Playback:OutroStopLastSeconds", stored)).Current.OutroStopLastSeconds);

    [Fact]
    public async Task SavingSecondsOnThePage_IsWhatTheToggleTurnsBackOn()
    {
        await Service().SaveAsync(new AppSettings { OutroStopSeconds = 9 });

        Assert.Equal(9, FromOverlay().Current.OutroStopLastSeconds);
    }

    [Fact]
    public async Task NewVenuePlaceholderImageId_DefaultsToNone_AndRoundTripsThroughTheOverlay()
    {
        var image = Guid.NewGuid();
        var service = Service();
        Assert.Null(service.Current.NewVenuePlaceholderImageId);

        await service.SaveAsync(new AppSettings { NewVenuePlaceholderImageId = image });

        Assert.Equal(image, FromOverlay().Current.NewVenuePlaceholderImageId);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    public void NewVenuePlaceholderImageId_ReadsAnythingThatIsNotAnIdAsNone(string stored)
        => Assert.Null(Service(new KeyValuePair<string, string?>("Venues:NewVenuePlaceholderImageId", stored)).Current.NewVenuePlaceholderImageId);

    /// <summary>Saved alone like the backgrounds, and none must clear an image saved before.</summary>
    [Fact]
    public async Task SaveNewVenuePlaceholderImageAsync_WritesItsKeysAlone_AndNoneClearsThem()
    {
        var image = Guid.NewGuid();
        var service = Service();
        await service.SaveNewVenueBackgroundsAsync(VenueBackgrounds.Advanced);

        await service.SaveNewVenuePlaceholderImageAsync(image, ImageScaling.Fill);
        var saved = FromOverlay().Current;
        Assert.Equal((VenueBackgrounds.Advanced, image, ImageScaling.Fill),
            (saved.NewVenueBackgrounds, saved.NewVenuePlaceholderImageId, saved.NewVenuePlaceholderImageScaling));

        await service.SaveNewVenuePlaceholderImageAsync(null, null);
        var cleared = FromOverlay().Current;
        Assert.Equal((VenueBackgrounds.Advanced, (Guid?)null, (ImageScaling?)null),
            (cleared.NewVenueBackgrounds, cleared.NewVenuePlaceholderImageId, cleared.NewVenuePlaceholderImageScaling));
    }

    [Fact]
    public async Task NewVenuePlaceholderImageScaling_DefaultsToTheImagesOwn_AndRoundTripsThroughTheOverlay()
    {
        var service = Service();
        Assert.Null(service.Current.NewVenuePlaceholderImageScaling);

        await service.SaveAsync(new AppSettings { NewVenuePlaceholderImageScaling = ImageScaling.Stretch });

        Assert.Equal(ImageScaling.Stretch, FromOverlay().Current.NewVenuePlaceholderImageScaling);
    }

    [Theory]
    [InlineData("fill", ImageScaling.Fill)]
    [InlineData("Original", ImageScaling.Original)]
    [InlineData("zoom", null)]
    [InlineData("9", null)]
    [InlineData("", null)]
    public void NewVenuePlaceholderImageScaling_ReadsAnythingItCannotNameAsTheImagesOwn(string stored, ImageScaling? expected)
        => Assert.Equal(expected, Service(new KeyValuePair<string, string?>("Venues:NewVenuePlaceholderImageScaling", stored)).Current.NewVenuePlaceholderImageScaling);

    /// <summary>A hand-edited duration the select does not offer reads, and saves, as the nearest one it does.</summary>
    [Theory]
    [InlineData("00:00:12", 10)]
    [InlineData("00:00:13", 15)]
    [InlineData("00:00:01", 5)]
    [InlineData("00:05:00", 30)]
    [InlineData("00:00:20", 20)]
    public async Task AdDefaultDurationSeconds_ReadsAndSavesAsTheNearestChoice(string stored, double expected)
    {
        var service = Service(new KeyValuePair<string, string?>("Ads:DefaultDuration", stored));
        Assert.Equal(expected, service.Current.AdDefaultDurationSeconds);

        await Service().SaveAsync(new AppSettings { AdDefaultDurationSeconds = TimeSpan.Parse(stored).TotalSeconds });
        Assert.Equal(expected, FromOverlay().Current.AdDefaultDurationSeconds);
    }

    private AppSettingsService FromOverlay()
        => new(new ConfigurationBuilder().AddJsonFile(Path.Combine(_directory, AppSettingsService.OverlayFileName)).Build(),
            _ffmpeg, _breakMusic, _directory);

    [Fact]
    public void DefaultSearchMode_DefaultsToLocal_TodaysBehaviour()
        => Assert.Equal(AppSettings.LocalSearchMode, Service().Current.DefaultSearchMode);

    [Fact]
    public async Task DefaultSearchMode_RoundTripsThroughTheOverlay()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { DefaultSearchMode = "ExampleMediaProvider" });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal("ExampleMediaProvider", overlay.RootElement.GetProperty("Search").GetProperty("DefaultMode").GetString());

        Assert.Equal("ExampleMediaProvider",
            Service(new KeyValuePair<string, string?>("Search:DefaultMode", "ExampleMediaProvider")).Current.DefaultSearchMode);
    }

    [Fact]
    public async Task DefaultSearchMode_RoundTripsTheRememberSentinel()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { DefaultSearchMode = AppSettings.RememberLastSearchMode });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(AppSettings.RememberLastSearchMode, overlay.RootElement.GetProperty("Search").GetProperty("DefaultMode").GetString());

        Assert.Equal(AppSettings.RememberLastSearchMode,
            Service(new KeyValuePair<string, string?>("Search:DefaultMode", AppSettings.RememberLastSearchMode)).Current.DefaultSearchMode);
    }

    /// <summary>A hand-cleared value must not reach the panel as an empty mode name.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void DefaultSearchMode_BlankOverlay_FallsBackToLocal(string stored)
        => Assert.Equal(AppSettings.LocalSearchMode,
            Service(new KeyValuePair<string, string?>("Search:DefaultMode", stored)).Current.DefaultSearchMode);

    /// <summary>The folder applies live: the next song and probe look there, so no restart.</summary>
    [Fact]
    public async Task SaveAsync_ChangingTheFfmpegPath_ChecksAgainWithoutARestart()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { FFmpegPath = "/opt/ffmpeg" });

        Assert.False(service.RestartRequired);
        await _ffmpeg.Received(1).CheckAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveAsync_LeavingTheFfmpegPathAlone_DoesNotCheckAgain()
    {
        var service = Service(new KeyValuePair<string, string?>("FFmpegPath", "/opt/ffmpeg"));

        await service.SaveAsync(service.Current with { SegmentSeconds = 4 });

        await _ffmpeg.DidNotReceive().CheckAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>Cleared, it must reach the overlay as blank, or the old folder stays in force.</summary>
    [Fact]
    public async Task SaveAsync_ClearingTheFfmpegPath_WritesItBlank()
    {
        var service = Service(new KeyValuePair<string, string?>("FFmpegPath", "/opt/ffmpeg"));

        await service.SaveAsync(service.Current with { FFmpegPath = " " });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal(JsonValueKind.Null, overlay.RootElement.GetProperty("FFmpegPath").ValueKind);
    }

    [Fact]
    public async Task SaveAsync_LeavesRestartAlone_ForLiveSettings()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { StopFadeSeconds = 3, SegmentSeconds = 4 });

        Assert.False(service.RestartRequired);
    }

    [Fact]
    public void Current_FallsBackToTheDefaultPageSizes_WhenTheOverlayHasNone()
    {
        var current = Service().Current;

        Assert.Equal(AppSettings.DefaultPageSize, current.MediaPageSize);
        Assert.Equal(AppSettings.DefaultPageSize, current.UsersPageSize);
        Assert.Equal(AppSettings.DefaultPageSize, current.UserGroupsPageSize);
        Assert.Equal(AppSettings.DefaultPageSize, current.TipsPageSize);
        Assert.Equal(AppSettings.DefaultPageSize, current.VenuesPageSize);
        Assert.Equal(AppSettings.DefaultPerformanceHistoryPageSize, current.PerformanceHistoryPageSize);
    }

    [Fact]
    public void Current_ReadsEachPageSizeFromItsOwnKey()
    {
        var service = Service(
            new KeyValuePair<string, string?>("Pagination:Media", "11"),
            new KeyValuePair<string, string?>("Pagination:Users", "12"),
            new KeyValuePair<string, string?>("Pagination:UserGroups", "13"),
            new KeyValuePair<string, string?>("Pagination:Tips", "14"),
            new KeyValuePair<string, string?>("Pagination:Venues", "15"),
            new KeyValuePair<string, string?>("Pagination:PerformanceHistory", "16"));

        var current = service.Current;

        Assert.Equal(11, current.MediaPageSize);
        Assert.Equal(12, current.UsersPageSize);
        Assert.Equal(13, current.UserGroupsPageSize);
        Assert.Equal(14, current.TipsPageSize);
        Assert.Equal(15, current.VenuesPageSize);
        Assert.Equal(16, current.PerformanceHistoryPageSize);
    }

    [Theory]
    [InlineData("0", AppSettings.MinPageSize)]
    [InlineData("-5", AppSettings.MinPageSize)]
    [InlineData("100000", AppSettings.MaxPageSize)]
    public void Current_ClampsAHandEditedPageSize(string configured, int expected)
    {
        var service = Service(new KeyValuePair<string, string?>("Pagination:Media", configured));

        Assert.Equal(expected, service.Current.MediaPageSize);
    }

    [Fact]
    public async Task SaveAsync_WritesThePageSizes_Clamped()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { MediaPageSize = 50, UsersPageSize = 0 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        var pagination = overlay.RootElement.GetProperty("Pagination");
        Assert.Equal(50, pagination.GetProperty("Media").GetInt32());
        Assert.Equal(AppSettings.MinPageSize, pagination.GetProperty("Users").GetInt32());
    }

    [Fact]
    public void Current_FallsBackToNull_WhenTheOverlayHasNoMediaDirectory()
    {
        Assert.Null(Service().Current.MediaDirectory);
    }

    [Fact]
    public void DefaultMediaDirectory_IsUserProfileKaraoke()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "karaoke");

        Assert.Equal(expected, Service().DefaultMediaDirectory);
    }

    [Fact]
    public void Current_TrimsAHandEditedMediaDirectory()
    {
        var service = Service(new KeyValuePair<string, string?>("Plugins:MediaDirectory", "  /data/karaoke  "));

        Assert.Equal("/data/karaoke", service.Current.MediaDirectory);
    }

    [Fact]
    public async Task SaveAsync_WritesTheMediaDirectoryTrimmed()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { MediaDirectory = "  /data/karaoke  " });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal("/data/karaoke", overlay.RootElement.GetProperty("Plugins").GetProperty("MediaDirectory").GetString());
    }

    [Fact]
    public async Task SaveAsync_OmitsTheMediaDirectory_WhenLeftBlank()
    {
        var service = Service();

        await service.SaveAsync(new AppSettings { MediaDirectory = "   " });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.False(overlay.RootElement.TryGetProperty("Plugins", out _));
    }

    /// <summary>The overlay also carries keys put there by hand (a log level, a secret store);
    /// saving the page must leave them as they are.</summary>
    [Fact]
    public async Task SaveAsync_KeepsKeysThePageDoesNotEdit()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            """{ "Logging": { "LogLevel": { "Default": "Debug" } }, "MediaStream": { "SegmentSeconds": 6, "Threads": 2 } }""");

        await Service().SaveAsync(new AppSettings { SegmentSeconds = 4 });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.Equal("Debug", overlay.RootElement.GetProperty("Logging").GetProperty("LogLevel").GetProperty("Default").GetString());
        var stream = overlay.RootElement.GetProperty("MediaStream");
        Assert.Equal((4, 2), (stream.GetProperty("SegmentSeconds").GetInt32(), stream.GetProperty("Threads").GetInt32()));
    }

    [Fact]
    public async Task SaveAsync_AMediaDirectoryClearedToBlank_IsRemovedFromTheOverlay()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName),
            """{ "Plugins": { "MediaDirectory": "/data/old" } }""");

        await Service().SaveAsync(new AppSettings { MediaDirectory = "" });

        using var overlay = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(_directory, AppSettingsService.OverlayFileName)));
        Assert.False(overlay.RootElement.TryGetProperty("Plugins", out _));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
