using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The lyric bar, which has no content of its own to send: always null.</summary>
/// <remarks>The bars and the outro box are worked out from a song's words
/// (<see cref="ScreenLyricProgressBuilder"/>) and ride <see cref="SetTimedLyricsCommand.Progress"/>
/// with them, so one song's bars can never sit over another song's words. This source exists so
/// every component has one and the provider treats them all alike; the layout still places the bar.</remarks>
internal sealed class LyricProgressSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.LyricProgress;

    /// <summary>Nothing: the words' own sends carry it.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed) => new SubscriptionSet();

    public Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
        => Task.FromResult<ScreenComponentContent?>(null);
}
