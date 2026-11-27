using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>What one screen component shows, and what moves it. One class per component; the
/// provider asks every one alike and holds no component's rules itself.</summary>
/// <remarks>Where a component goes and when it shows are the layout's, sent apart; a source only
/// answers what it says. Read only what a plugin display could read.</remarks>
internal interface IScreenComponentSource
{
    /// <summary>The component this answers for.</summary>
    ScreenItem Item { get; }

    /// <summary>Subscribes to whatever moves this component's content and calls
    /// <paramref name="changed"/> when it does. Cheap, and may be called often: the provider settles
    /// a burst into one read. A venue edit, a layout draft and a screen joining are the provider's
    /// to hear, not a source's.</summary>
    IDisposable Watch(IMessageBroker broker, Action changed);

    /// <summary>What it shows now, or null for nothing. Never throws for "nothing to show"; a throw
    /// is a read that failed and costs only this component.</summary>
    Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default);
}

/// <summary>What one redraw pass reads every component against, read once for all of them.</summary>
/// <param name="Venue">The selected venue, or null with none.</param>
/// <param name="Layout">The layout on screen, a draft being edited included; normalised.</param>
/// <param name="Services">Where a source resolves what it reads, on use: playback and the services
/// behind it take every display, this one included, so nothing is resolved up front.</param>
/// <param name="PerformanceUnderWay">Someone is at the mic, playing or paused; an ad is not.</param>
internal sealed record ScreenComponentContext(Venue? Venue, ScreenLayout Layout, IServiceProvider? Services, bool PerformanceUnderWay);
