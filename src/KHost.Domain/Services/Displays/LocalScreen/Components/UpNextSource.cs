using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The next singer and their song, the first of what the marquee names.</summary>
internal sealed class UpNextSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.UpNext;

    public IDisposable Watch(IMessageBroker broker, Action changed)
        => broker.Subscribe<UpNextChanged>(_ => changed());

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (context.Services?.GetService<IUpNextService>() is not { } upNext) return null;

        var next = (await upNext.ReadAsync(1, cancellationToken)).FirstOrDefault();
        if (ScreenComponentSources.Clean(next?.Singer) is not { } singer) return null;

        return new UpNextContent { Singer = singer, Song = ScreenComponentSources.Clean(next!.Title) };
    }
}
