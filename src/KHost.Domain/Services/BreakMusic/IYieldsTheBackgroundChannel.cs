namespace KHost.Domain.Services.BreakMusic;

/// <summary>Break music that gives the screen's background channel up to something else's audio.</summary>
/// <remarks>The host's own, not the plugin contract, beside <see cref="KHost.Abstractions.Services.IBreakMusicService"/>
/// on the same singleton.</remarks>
public interface IYieldsTheBackgroundChannel
{
    /// <summary>As <see cref="KHost.Abstractions.Services.IBreakMusicService.SuspendAsync"/>, for audio
    /// that loads into the background channel (an ad's voiceover). A bed on that channel is stopped
    /// rather than kept playing silent, whatever the venue chose for a song: the channel keeps its
    /// mute for the next source, so the voiceover would play at nothing. A bed the host paused there
    /// stays Paused but gives the element up, and loads again when the host presses Play; a bed the
    /// host stopped is not touched.</summary>
    Task SuspendForBackgroundAudioAsync(CancellationToken cancellationToken = default);
}
