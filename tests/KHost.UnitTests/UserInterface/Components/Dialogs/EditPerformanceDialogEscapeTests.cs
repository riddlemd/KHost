using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc in Edit Performance, whose form holds only the alias: key, tempo, levels, Short and
/// the background must ask too. Opened through the real DialogService and DialogHost, so "asks" is
/// the Unsaved changes dialog on screen and "closed" is the edit dialog gone, its caller told it was
/// cancelled.</summary>
public class EditPerformanceDialogEscapeTests : BunitContext
{
    private const string Sliders = ".kh-song-control--slider .kh-song-control__track";
    private const string Save = ".kh-edit-performance-dialog__save-btn";
    private const string Prompt = ".kh-unsaved-changes-dialog";

    private readonly DialogService _dialogs = new(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());
    private readonly IAudioTrackService _audioTracks = Substitute.For<IAudioTrackService>();
    private readonly IAppSettingsService _appSettings = Substitute.For<IAppSettingsService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IVisualiserPresetService _presets = Substitute.For<IVisualiserPresetService>();
    private readonly ITimedLyricsService _timedLyrics = Substitute.For<ITimedLyricsService>();
    private readonly Venue _venue = new() { Name = "Bar", Settings = new() { AllowAliases = true, DefaultBackingVolume = 80 } };
    private readonly Performance _performance = new()
    {
        Id = Guid.NewGuid(), SingerId = Guid.NewGuid(), MediaId = Guid.NewGuid(), Pitch = -2, Tempo = 15, SungAs = "flo", QueuePosition = 2,
    };
    private readonly Media _media = new() { Id = Guid.NewGuid(), FilePath = "/music/duet.mp3", Title = "Duet" };
    private int _cancelled;

    public EditPerformanceDialogEscapeTests()
    {
        this.AddKHostTestDefaults();

        _appSettings.Current.Returns(new AppSettings());
        _audioTracks.ReadTracksAsync(_media.FilePath, Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<AudioTrack>>(
        [
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal"),
        ]));
        _venues.ReadSelectedVenueAsync().Returns(_ => _venue);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new TimedLyrics
        {
            DurationSeconds = 60, Bounds = new LyricBox(0, 0, 640, 360), Pages = [new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 5 }],
        });
        _presets.ReadAll().Returns([new VisualiserPreset { Name = "_Mig_049", Source = VisualiserPresetSource.Bundled }]);

        var plans = Substitute.For<IShortModePlans>();
        plans.Enabled.Returns(true);
        plans.IsOfferedAsync(_media, Arg.Any<CancellationToken>()).Returns(true);
        plans.StatusOf(_media.Id).Returns(ShortPlanStatus.Working);

        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton(_audioTracks);
        Services.AddSingleton(_appSettings);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton(_venues);
        Services.AddSingleton(_timedLyrics);
        Services.AddSingleton(Substitute.For<ISourcePictureProbe>());
        Services.AddSingleton(_presets);
        Services.AddSingleton(Substitute.For<IVideoBackdropService>());
        Services.AddSingleton(plans);
    }

    [Fact]
    public async Task Escape_WithNothingChanged_Closes()
    {
        var host = await OpenAsync();

        PressEscape(host);

        AssertClosedWithoutAsking(host);
    }

    [Fact]
    public async Task Escape_AfterTheAliasChangeReachedDotNet_Asks()
    {
        var host = await OpenAsync();
        host.Find("#edit-performance-sung-as").Change("DJ P");

        PressEscape(host);

        AssertAsked(host);
    }

    [Theory]
    [InlineData(0)] // key
    [InlineData(1)] // tempo
    [InlineData(2)] // backing vocals level
    public async Task Escape_AfterASongControl_Asks(int control)
    {
        var host = await OpenAsync();
        host.FindAll(Sliders)[control].Change("4");

        PressEscape(host);

        AssertAsked(host);
    }

    [Fact]
    public async Task Escape_AfterTickingShort_Asks()
    {
        var host = await OpenAsync();
        host.Find("#edit-performance-short").Change(true);

        PressEscape(host);

        AssertAsked(host);
    }

    [Fact]
    public async Task Escape_AfterChoosingABackground_Asks()
    {
        var host = await OpenAsync();
        host.Find("#edit-performance-background").Change(nameof(PerformanceBackgroundType.Black));

        PressEscape(host);

        AssertAsked(host);
    }

    /// <summary>With aliases off there is no form at all, and a key change still counts.</summary>
    [Fact]
    public async Task Escape_AtAVenueWithoutAliases_AfterAKeyChange_Asks()
    {
        _venue.Settings.AllowAliases = false;
        var host = await OpenAsync();
        host.FindAll(Sliders)[0].Change("4");

        PressEscape(host);

        AssertAsked(host);
    }

    private static void PressEscape(IRenderedComponent<DialogHost> host)
        => host.FindAll("[data-kh-escape]").Last().Click();

    private void AssertAsked(IRenderedComponent<DialogHost> host)
    {
        host.WaitForElement(Prompt);
        Assert.Equal(0, _cancelled);
        Assert.NotEmpty(host.FindAll(Save));
    }

    private void AssertClosedWithoutAsking(IRenderedComponent<DialogHost> host)
    {
        host.WaitForAssertion(() => Assert.Equal(1, _cancelled));
        Assert.Empty(host.FindAll(Save));
        Assert.Empty(host.FindAll(Prompt));
    }

    private async Task<IRenderedComponent<DialogHost>> OpenAsync()
    {
        var host = Render<DialogHost>();
        await _dialogs.RequestEditPerformanceAsync(_performance, _media, "Ann", _ => Task.CompletedTask, onCancel: () => _cancelled++);
        host.WaitForElement(Save);
        host.WaitForElement(".kh-song-control");
        host.WaitForAssertion(() => Assert.False(host.Find(Save).HasAttribute("disabled")));
        return host;
    }
}
