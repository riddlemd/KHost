namespace KHost.Domain.Services.BreakMusic;

/// <summary>A break music provider whose bed plays on the screen's background channel, the one an
/// ad's voiceover also loads into.</summary>
/// <remarks>The host's own, not the plugin contract: only the library provider plays there. A plugin
/// that plays in another app (Spotify, YouTube Music) can be muted under a voiceover, since the two
/// never share an element.</remarks>
public interface IPlaysOnTheBackgroundChannel;
