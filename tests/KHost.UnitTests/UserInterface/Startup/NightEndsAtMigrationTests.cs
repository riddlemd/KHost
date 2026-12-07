using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Startup;

/// <summary>"Night ends at" moved from App Settings to the venue: an install from before the move
/// keeps its cut-off at every venue. Real overlay file, real reload.</summary>
public class NightEndsAtMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-night-migration-{Guid.NewGuid():n}");
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly Venue _bar = new() { Id = Guid.NewGuid(), Name = "Bar" };
    private readonly Venue _club = new() { Id = Guid.NewGuid(), Name = "Club" };
    private IConfigurationRoot? _configuration;

    public NightEndsAtMigrationTests()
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

    private NightEndsAtMigration Start()
    {
        (_configuration as IDisposable)?.Dispose();
        _configuration = new ConfigurationBuilder().AddJsonFile(OverlayPath, optional: true, reloadOnChange: false).Build();

        var settings = new AppSettingsService(
            _configuration, Substitute.For<IFFmpegService>(), Substitute.For<IBreakMusicService>(), _directory);

        return new NightEndsAtMigration(settings, _venues, NullLogger<NightEndsAtMigration>.Instance);
    }

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheCutOffAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" }, "Playback": { "OutroStopSeconds": 3 } }""");

        await Start().RunAsync();

        Assert.Equal(new TimeOnly(6, 0), _bar.Settings.NightEndsAt);
        Assert.Equal(new TimeOnly(6, 0), _club.Settings.NightEndsAt);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Show:NightEndsAt"]);
        Assert.Equal("3", _configuration["Playback:OutroStopSeconds"]);
        Assert.DoesNotContain("\"Show\"", await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>Once only: with the key gone, a venue's own later choice is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_TouchesNoVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.NightEndsAt = new TimeOnly(2, 0);

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(new TimeOnly(2, 0), _bar.Settings.NightEndsAt);
    }

    [Fact]
    public async Task RunAsync_WithNoCutOffSaved_TouchesNothing()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "OutroStopSeconds": 3 } }""");
        var before = await File.ReadAllTextAsync(OverlayPath);

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(before, await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>4:00 am is what a venue naming no cut-off already counts from, and a hand-edited
    /// value naming no time read as 4:00 am: neither is written onto a venue.</summary>
    [Theory]
    [InlineData("04:00")]
    [InlineData("late")]
    public async Task RunAsync_TheDefaultOrAnUnreadableCutOff_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Show": { "NightEndsAt": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Show:NightEndsAt"]);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheKeyForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("06:00", await File.ReadAllTextAsync(OverlayPath));
    }
}
