namespace KHost.Domain.Services.Playback;

/// <summary>Whether a singer's song is on its way up, asked before anything is chosen for the main
/// channel.</summary>
/// <remarks>Host-only, so not on the plugin-facing <c>IPlaybackService</c>; the playback singleton
/// answers it, read by a type test. <c>IPlaybackService.CurrentPerformance</c> is set only partway
/// through a load, and playback refuses an ad for the whole of it.</remarks>
public interface ISongLoading
{
    /// <summary>True from the moment a song is asked to load until its load has finished or failed.</summary>
    bool SongIsLoading { get; }
}
