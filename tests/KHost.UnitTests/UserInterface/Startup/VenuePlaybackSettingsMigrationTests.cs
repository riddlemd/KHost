using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Startup;

/// <summary>Playback App Settings that moved to the venue: an install from before the move keeps
/// what it had at every venue. Real overlay file, real reload.</summary>
public class VenuePlaybackSettingsMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-playback-migration-{Guid.NewGuid():n}");
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly Venue _bar = new() { Id = Guid.NewGuid(), Name = "Bar" };
    private readonly Venue _club = new() { Id = Guid.NewGuid(), Name = "Club" };
    private IConfigurationRoot? _configuration;

    public VenuePlaybackSettingsMigrationTests()
    {
        Directory.CreateDirectory(_directory);
        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue> { Items = [_bar, _club] });
    }

    private string OverlayPath => Path.Combine(_directory, AppSettingsService.OverlayFileName);

    public void Dispose()
    {
        (_configuration as IDisposable)?.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private VenuePlaybackSettingsMigration Start()
    {
        (_configuration as IDisposable)?.Dispose();
        _configuration = new ConfigurationBuilder().AddJsonFile(OverlayPath, optional: true, reloadOnChange: false).Build();

        var settings = new AppSettingsService(
            _configuration, Substitute.For<IFFmpegService>(), Substitute.For<IBreakMusicService>(), _directory);

        return new VenuePlaybackSettingsMigration(settings, _venues, NullLogger<VenuePlaybackSettingsMigration>.Instance);
    }

    [Fact]
    public async Task RunAsync_NothingSaved_TouchesNothing()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "OutroStopSeconds": 3 } }""");
        var before = await File.ReadAllTextAsync(OverlayPath);

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(before, await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Stop fade ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheStopFadeAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08", "OutroStopSeconds": 3 } }""");

        await Start().RunAsync();

        Assert.Equal(8, _bar.Settings.StopFadeSeconds);
        Assert.Equal(8, _club.Settings.StopFadeSeconds);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Playback:StopFadeDuration"]);
        Assert.Equal("3", _configuration["Playback:OutroStopSeconds"]);
    }

    /// <summary>Once only: with the key gone, a venue's own later fade is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnStopFade()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.StopFadeSeconds = 2;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(2, _bar.Settings.StopFadeSeconds);
    }

    /// <summary>Five seconds is what a venue that never chose already fades over, and a value naming
    /// no time could not be honoured either: neither is written onto a venue.</summary>
    [Theory]
    [InlineData("00:00:05")]
    [InlineData("soon")]
    public async Task RunAsync_TheDefaultOrAnUnreadableStopFade_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "StopFadeDuration": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_bar.Settings.StopFadeSeconds);
        Assert.Null(_configuration!["Playback:StopFadeDuration"]);
    }

    /// <summary>As the stop honoured it: a hand-edited value off the page's choices is kept, one
    /// below zero was no fade, and past the longest honoured it is that.</summary>
    [Theory]
    [InlineData("00:00:02.5", 2.5)]
    [InlineData("00:00:07", 7)]
    [InlineData("-00:00:02", 0)]
    [InlineData("00:20:00", 600)]
    public async Task RunAsync_AStopFade_IsCarriedAsItWasHonoured(string saved, double expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "StopFadeDuration": "{{saved}}" } }""");

        await Start().RunAsync();

        Assert.Equal(expected, _bar.Settings.StopFadeSeconds);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheStopFadeForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("00:00:08", await File.ReadAllTextAsync(OverlayPath));
    }
}
