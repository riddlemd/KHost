using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UnitTests.Abstractions.Services;

// A provider built before muting existed must read as "can't", so the host stops it for a song as it
// always has, rather than leaving it playing out loud over the singer.
public class BreakMusicProviderMuteDefaultsTests
{
    [Fact]
    public async Task MuteAsync_NotImplemented_SaysItCannot()
    {
        IBreakMusicProvider provider = new OlderProvider();

        Assert.False(await provider.MuteAsync(TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public async Task UnmuteAsync_NotImplemented_DoesNothing()
    {
        IBreakMusicProvider provider = new OlderProvider();

        await provider.UnmuteAsync(TimeSpan.FromSeconds(1.5));
    }

    /// <summary>Only the members a provider had to write before muting existed.</summary>
    private sealed class OlderProvider : IBreakMusicProvider
    {
        public string DisplayName => "Older";
        public string SourceName => "Older";
        public BreakMusicTrack? CurrentTrack => null;
        public Task<bool> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(TimeSpan? fadeDuration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetVolumeAsync(float volume, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
