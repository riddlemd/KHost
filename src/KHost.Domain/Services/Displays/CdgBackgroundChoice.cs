using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.Displays;

/// <summary>A display provider whose display draws a CD+G's graphics itself, from the disc's own bytes,
/// so it can key the disc's background out over what lies behind the words.</summary>
/// <remarks>Host-only, and not on <see cref="IDisplayProvider"/>: the screen's page is the host's own,
/// and a plugin display has no way to fetch and draw the bytes. Only the local screen implements it;
/// a receiver and a display that wants the words burned in keep the disc's own encoded picture.</remarks>
public interface IDrawsCdgGraphics
{
    /// <summary>The connected display draws CD+G graphics itself; false with nothing connected.</summary>
    bool DrawsCdgGraphics { get; }
}

/// <summary>Whether a CD+G song starting now plays over the venue's background rather than the disc's.</summary>
public interface ICdgBackgroundChoice
{
    /// <summary>True when the connected display draws a CD+G itself (<see cref="IDrawsCdgGraphics"/>)
    /// and the venue in effect, a host's overrides laid on, asks for
    /// <see cref="CdgBackground.ShowVenue"/>. Never throws: anything it cannot read keeps the disc's.</summary>
    Task<bool> ShowsVenueAsync(CancellationToken cancellationToken = default);
}

/// <summary>Asks the connected display, then the selected venue.</summary>
/// <remarks>The providers are resolved on each ask, as <see cref="ConnectedDisplayCodecs"/> does: a
/// display provider takes the stream service, and the renderer asking this takes the stream service too.</remarks>
internal sealed class ConnectedDisplayCdgBackground(
    IServiceProvider services, ILogger<ConnectedDisplayCdgBackground> logger) : ICdgBackgroundChoice
{
    public async Task<bool> ShowsVenueAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // The display first: a receiver never reads the venue, so its songs cost no venue read.
            if (ConnectedDisplay.Find(services.GetServices<IDisplayProvider>()) is not { Provider: IDrawsCdgGraphics { DrawsCdgGraphics: true } })
                return false;

            if (services.GetService<IVenuesService>() is not { } venues) return false;

            var venue = await venues.ReadSelectedVenueAsync();
            return venue?.Settings.CdgBackground == CdgBackground.ShowVenue;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Decoration: the song plays as it always did.
            logger.LogWarning(ex, "Could not read what a CD+G song plays over; it keeps the disc's own background");
            return false;
        }
    }
}
