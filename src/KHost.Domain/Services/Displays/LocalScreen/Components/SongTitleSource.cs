using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The song being sung and its artist, while a performance is under way; an ad names nothing.</summary>
internal sealed class SongTitleSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.SongTitle;

    public IDisposable Watch(IMessageBroker broker, Action changed)
        => broker.Subscribe<PlaybackChanged>(_ => changed());

    public Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (!context.PerformanceUnderWay
            || context.Services?.GetService<IPlaybackService>()?.CurrentMedia is not { } media
            || ScreenComponentSources.Clean(media.Title) is not { } title)
            return Task.FromResult<ScreenComponentContent?>(null);

        return Task.FromResult<ScreenComponentContent?>(new SongTitleContent
        {
            Title = title,
            Artist = ScreenComponentSources.Clean(media.Artist),
        });
    }
}
