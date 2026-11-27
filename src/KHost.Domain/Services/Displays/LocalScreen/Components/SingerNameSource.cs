using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>Who is on the mic, as the room should see them, while a performance is under way.</summary>
/// <remarks>The name playback settled at load, alias rule applied, so the screen, the intro card and
/// the console agree.</remarks>
internal sealed class SingerNameSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.SingerName;

    public IDisposable Watch(IMessageBroker broker, Action changed)
        => broker.Subscribe<PlaybackChanged>(_ => changed());

    public Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (!context.PerformanceUnderWay
            || ScreenComponentSources.Clean(context.Services?.GetService<IPlaybackService>()?.CurrentSingerName) is not { } name)
            return Task.FromResult<ScreenComponentContent?>(null);

        return Task.FromResult<ScreenComponentContent?>(new SingerNameContent { Name = name });
    }
}
