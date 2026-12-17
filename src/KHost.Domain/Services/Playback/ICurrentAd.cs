namespace KHost.Domain.Services.Playback;

/// <summary>The ad holding the main channel, as the console names it.</summary>
/// <remarks>Host-only, so not on the plugin-facing <c>IPlaybackService</c>: the same singleton,
/// registered again under this. <c>IPlaybackService.CurrentMedia</c> cannot name a voiceover-only
/// ad, which loads nothing on the main channel.</remarks>
public interface ICurrentAd
{
    /// <summary>The ad's picture's title, else its sound's; null while no ad is on.</summary>
    string? Title { get; }
}
