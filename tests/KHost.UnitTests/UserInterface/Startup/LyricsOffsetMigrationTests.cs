using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Startup;

/// <summary>The lyrics offset moved from App Settings to the venue: an install from before the move
/// keeps its offset at every venue. Real overlay file, real reload.</summary>
public class LyricsOffsetMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-offset-migration-{Guid.NewGuid():n}");
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly Venue _bar = new() { Id = Guid.NewGuid(), Name = "Bar" };
    private readonly Venue _club = new() { Id = Guid.NewGuid(), Name = "Club" };
    private IConfigurationRoot? _configuration;

    public LyricsOffsetMigrationTests()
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

    private LyricsOffsetMigration Start()
    {
        (_configuration as IDisposable)?.Dispose();
        _configuration = new ConfigurationBuilder().AddJsonFile(OverlayPath, optional: true, reloadOnChange: false).Build();

        var settings = new AppSettingsService(
            _configuration, Substitute.For<IFFmpegService>(), Substitute.For<IBreakMusicService>(), _directory);

        return new LyricsOffsetMigration(settings, _venues, NullLogger<LyricsOffsetMigration>.Instance);
    }

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheOffsetAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": -120, "OutroStopSeconds": 3 } }""");

        await Start().RunAsync();

        Assert.Equal(-120, _bar.Settings.LyricsOffsetMilliseconds);
        Assert.Equal(-120, _club.Settings.LyricsOffsetMilliseconds);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Playback:LyricsOffsetMilliseconds"]);
        Assert.Equal("3", _configuration["Playback:OutroStopSeconds"]);
    }

    /// <summary>Once only: with the key gone, a venue's own later offset is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_TouchesNoVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": -120 } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.LyricsOffsetMilliseconds = 30;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(30, _bar.Settings.LyricsOffsetMilliseconds);
    }

    [Fact]
    public async Task RunAsync_WithNoOffsetSaved_TouchesNothing()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "OutroStopSeconds": 3 } }""");
        var before = await File.ReadAllTextAsync(OverlayPath);

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(before, await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>The offset is held as it was honoured: one past the limit was the limit to every song.</summary>
    [Fact]
    public async Task RunAsync_AnOffsetPastTheLimit_IsCarriedAsTheLimit()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": 9000 } }""");

        await Start().RunAsync();

        Assert.Equal(2000, _bar.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>None, or a value naming no number (which read as none), is what a venue already has.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("\"soon\"")]
    public async Task RunAsync_NoOffsetOrAnUnreadableOne_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "LyricsOffsetMilliseconds": {{saved}} } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Playback:LyricsOffsetMilliseconds"]);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheKeyForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": -120 } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("-120", await File.ReadAllTextAsync(OverlayPath));
    }
}
