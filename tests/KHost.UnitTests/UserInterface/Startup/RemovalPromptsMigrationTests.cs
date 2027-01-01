using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Startup;

// MIGRATION: tests of RemovalPromptsMigration; remove with it (no supported update path before 2.4.0)
/// <summary>The two "ask before removing" ticks moved from the venue to App Settings: an install
/// from before the move keeps what its selected venue said. Real overlay file, real reload.</summary>
public class RemovalPromptsMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-prompts-migration-{Guid.NewGuid():n}");
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private IConfigurationRoot? _configuration;

    public RemovalPromptsMigrationTests() => Directory.CreateDirectory(_directory);

    private string OverlayPath => Path.Combine(_directory, AppSettingsService.OverlayFileName);

    public void Dispose()
    {
        (_configuration as IDisposable)?.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private void SelectedVenueAsks(bool singer, bool song)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "Bar",
            Settings = new Venue.VenueSettings { PromptBeforeRemovingSinger = singer, PromptBeforeRemovingPerformance = song },
        });

    private (RemovalPromptsMigration Migration, AppSettingsService Settings) Start()
    {
        // Rebuilt per run, as a restart would: the file is re-read, not carried over in memory.
        (_configuration as IDisposable)?.Dispose();
        _configuration = new ConfigurationBuilder().AddJsonFile(OverlayPath, optional: true, reloadOnChange: false).Build();

        var settings = new AppSettingsService(
            _configuration, Substitute.For<IFFmpegService>(), Substitute.For<IBreakMusicService>(), _directory);

        return (new RemovalPromptsMigration(settings, _venues, NullLogger<RemovalPromptsMigration>.Instance), settings);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task RunAsync_TakesWhatTheSelectedVenueSaid(bool singer, bool song)
    {
        SelectedVenueAsks(singer, song);
        var (migration, settings) = Start();

        await migration.RunAsync();

        Assert.Equal(singer, settings.Current.PromptBeforeRemovingSinger);
        Assert.Equal(song, settings.Current.PromptBeforeRemovingPerformance);
    }

    [Fact]
    public async Task RunAsync_KeepsEveryOtherKeyInTheOverlay()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "MediaStream": { "SegmentSeconds": 5 }, "Interface": { "CloseDialogsOnOutsideClick": true } }""");
        SelectedVenueAsks(false, false);
        var (migration, settings) = Start();

        await migration.RunAsync();

        Assert.Equal(5, settings.Current.SegmentSeconds);
        Assert.True(settings.Current.CloseDialogsOnOutsideClick);
        Assert.Null(_configuration!["Playback:OutroStopSeconds"]);
    }

    /// <summary>Once only: what the host has since saved in App Settings is theirs, whichever venue
    /// is selected at a later start.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesWhatAppSettingsHolds()
    {
        SelectedVenueAsks(true, true);
        await Start().Migration.RunAsync();

        SelectedVenueAsks(false, false);
        var (migration, settings) = Start();
        await migration.RunAsync();

        Assert.True(settings.Current.PromptBeforeRemovingSinger);
        Assert.True(settings.Current.PromptBeforeRemovingPerformance);
    }

    [Fact]
    public async Task RunAsync_WithNoVenueSelected_WritesNothing()
    {
        _venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        await Start().Migration.RunAsync();

        Assert.False(File.Exists(OverlayPath));
    }
}
