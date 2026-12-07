using KHost.Abstractions.Models;

namespace KHost.Domain.Services.BreakMusic;

/// <summary>A display that can bring a background bed in from silence rather than at full.</summary>
/// <remarks>The host's own, not the plugin contract: the library provider asks the screens for it when
/// starting, and any other display gets the plain load.</remarks>
public interface IFadesInBackground
{
    Task LoadBackgroundAsync(BackgroundLoad background, TimeSpan fadeIn, CancellationToken cancellationToken = default);
}
