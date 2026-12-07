namespace KHost.Domain.Services.BreakMusic;

/// <summary>A display that can silence a background bed while it keeps playing, and bring it back.</summary>
/// <remarks>The host's own, not the plugin contract, like <see cref="IFadesInBackground"/>: the library
/// provider asks the screens for it when a song takes the room, and any other display is stopped.</remarks>
public interface IMutesBackground
{
    Task MuteBackgroundAsync(bool muted, TimeSpan fade, CancellationToken cancellationToken = default);
}
