using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>Names the break music; says what is playing, not what is cued.</summary>
internal sealed class BreakMusicCardSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.BreakMusicCard;

    /// <summary>A start, pause or hand-off, and a provider moving to the next track, which it says apart.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed)
    {
        var subscriptions = new SubscriptionSet();
        subscriptions.Add(broker.Subscribe<BreakMusicChanged>(_ => changed()));
        subscriptions.Add(broker.Subscribe<BreakMusicTrackChanged>(_ => changed()));
        return subscriptions;
    }

    public Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(Read(context.Services?.GetService<IBreakMusicService>()));

    private static ScreenComponentContent? Read(IBreakMusicService? breakMusic)
    {
        // Playing only: Paused and Suspended both mean the room is hearing something else, and a
        // card naming a track nobody can hear is worse than no card.
        if (breakMusic?.State != BreakMusicState.Playing || breakMusic.CurrentTrack is not { } track)
            return null;

        // A provider that reports no title has nothing worth a place on the picture.
        if (string.IsNullOrWhiteSpace(track.Title))
            return null;

        return new BreakMusicCardContent
        {
            Title = track.Title,

            // Null rather than blank where the provider could not say, so the screen draws one
            // line instead of a gap it has to reason about.
            Artist = string.IsNullOrWhiteSpace(track.Artist) ? null : track.Artist,
        };
    }
}
