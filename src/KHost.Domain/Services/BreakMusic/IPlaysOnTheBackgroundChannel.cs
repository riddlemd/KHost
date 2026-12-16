namespace KHost.Domain.Services.BreakMusic;

/// <summary>A break music provider whose bed plays on the screen's background channel, the one an
/// ad's voiceover also loads into.</summary>
/// <remarks>The host's own, not the plugin contract: only the library provider plays there. A plugin
/// that plays in another app (Spotify, YouTube Music) can be muted under a voiceover, since the two
/// never share an element.</remarks>
public interface IPlaysOnTheBackgroundChannel
{
    /// <summary>The host paused this bed, and other audio is about to load into its element, which
    /// cannot hold both. Lets go of the element (the paused track's stream is closed, and the
    /// element's end report is no longer this bed's) but keeps the track, so a later resume loads it
    /// again rather than playing an element that holds something else, or nothing.</summary>
    /// <remarks>Never starts anything: the bed stays paused until the host says otherwise.</remarks>
    Task YieldWhilePausedAsync(CancellationToken cancellationToken = default);
}
