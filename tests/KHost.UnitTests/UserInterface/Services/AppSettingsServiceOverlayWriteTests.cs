using KHost.UserInterface.Models;
using System.Text.Json;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;

namespace KHost.UnitTests.UserInterface.Services;

/// <summary>Every save rewrites the one overlay file, so saves from two places at once (two console windows,
/// the startup break music migration) must not lose a key or leave a file KHost cannot start with.</summary>
public sealed class AppSettingsServiceOverlayWriteTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-settings-write-{Guid.NewGuid():n}");
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();

    public AppSettingsServiceOverlayWriteTests() => _breakMusic.ActiveProvider.Returns((IBreakMusicProvider?)null);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private AppSettingsService Service(string directory)
        => new(new ConfigurationBuilder().Build(), _ffmpeg, _breakMusic, directory);

    /// <summary>Unguarded, about a third of these rounds lost a key or threw, and one left invalid JSON.</summary>
    [Fact]
    public async Task TwoSavesAtOnce_KeepBothKeys_AndLeaveValidJson()
    {
        const int rounds = 100;
        var failures = new List<string>();

        for (var round = 0; round < rounds; round++)
        {
            var directory = Path.Combine(_directory, round.ToString());
            Directory.CreateDirectory(directory);
            var service = Service(directory);

            try
            {
                await Task.WhenAll(
                    Task.Run(() => service.SaveNewVenueBackgroundsAsync(VenueBackgrounds.Advanced)),
                    Task.Run(() => service.SaveColorBlindFriendlyLyricsAsync(true)));

                using var overlay = JsonDocument.Parse(
                    await File.ReadAllTextAsync(Path.Combine(directory, AppSettingsService.OverlayFileName)));
                var root = overlay.RootElement;
                if (!root.TryGetProperty("Venues", out var venues) || !venues.TryGetProperty("NewVenueBackgrounds", out _)
                    || !root.TryGetProperty("Playback", out var playback) || !playback.TryGetProperty("ColorBlindFriendlyLyrics", out _))
                    failures.Add($"round {round}: a key was lost");
            }
            catch (Exception ex)
            {
                failures.Add($"round {round}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        Assert.Empty(failures);
    }

    /// <summary>Written beside the overlay and moved over it, so the file is always whole; nothing is left behind.</summary>
    [Fact]
    public async Task ASave_LeavesOnlyTheOverlayInItsFolder()
    {
        Directory.CreateDirectory(_directory);
        var service = Service(_directory);

        await service.SaveNewVenueBackgroundsAsync(VenueBackgrounds.Advanced);
        await service.SaveAsync(new AppSettings { SegmentSeconds = 4 });

        Assert.Equal([AppSettingsService.OverlayFileName], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }
}
