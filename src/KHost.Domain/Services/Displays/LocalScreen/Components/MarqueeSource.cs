using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services.Hosts;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The marquee band, composed whole from the venue's settings and who is next.</summary>
/// <remarks>The singers are exactly what <see cref="IUpNextService"/> answers for the venue's count,
/// so the band and anything else naming who is next cannot disagree. Sent during a song too, even
/// at a venue that hides it then: the screen applies the moments, and keeps the band's room for the
/// whole song when any song moment is ticked.</remarks>
internal sealed class MarqueeSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.Marquee;

    /// <summary>Who is next, however the queue, the turns or the mic moved it. That covers the message's
    /// <c>{singers-count}</c> and <c>{songs-count}</c> too: <see cref="IUpNextService"/> announces after
    /// every queue and performance change, even one that moves no one who is next. A host picked,
    /// renamed or dropped moves <c>{host-name}</c>.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed)
    {
        var upNext = broker.Subscribe<UpNextChanged>(_ => changed());
        var host = broker.Subscribe<SelectedHostChanged>(_ => changed());
        return new Unsubscriber(upNext, host);
    }

    private sealed class Unsubscriber(params IDisposable[] subscriptions) : IDisposable
    {
        public void Dispose()
        {
            foreach (var subscription in subscriptions)
                subscription.Dispose();
        }
    }

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (context.Venue?.Settings is not { } settings
            || context.Services?.GetService<IUpNextService>() is not { } upNext)
            return null;

        var upcoming = await upNext.ReadAsync(settings.MarqueeSingerCount, cancellationToken);
        // The Singer Queue's own count, as its header badge shows it.
        var queued = context.Services?.GetService<ISingerQueueService>()?.Users ?? [];
        var songs = settings.MarqueeMessage?.Contains(MarqueeText.SongsTag, StringComparison.OrdinalIgnoreCase) == true
            ? await CountSongsAsync(context.Services, queued)
            : 0;
        var glyph = MarqueeEntrySegmenter.ResolveGlyph(settings.MarqueeDividerShape);
        var colors = settings.ResolveScreenColors();

        var segments = new List<MarqueeSegment>();
        foreach (var (entry, index) in upcoming.Select((entry, index) => (entry, index)))
        {
            // Glyph null means "None" was chosen: entries run together with no divider at all.
            if (index > 0 && glyph is not null)
                segments.Add(new MarqueeSegment { Text = "", Kind = MarqueeSegmentKind.Separator });

            segments.AddRange(MarqueeEntrySegmenter.ComposeSegments(entry, settings.MarqueeEntryFormat, settings.MarqueeNoSongFormat));
        }

        return new MarqueeContent
        {
            Entries = segments,
            Message = MarqueeText.ComposeMessage(settings.MarqueeMessage, queued.Count, songs,
                context.Services?.GetService<IHostsService>()?.Selected?.Name),

            BackgroundColor = colors.MarqueeBackground,
            TextColor = colors.MarqueeText,
            SingerColor = colors.MarqueeSinger,
            SongColor = colors.MarqueeSong,
            DividerColor = colors.MarqueeDivider,
            DividerGlyph = glyph,
            BackgroundOpacityPercent = settings.MarqueeBackgroundOpacity,
            FontSizePixels = settings.MarqueeFontSizePixels,
            ScrollSpeed = settings.MarqueeScrollSpeed,
            PinLabel = settings.MarqueePinLabel,
            OncePerPass = settings.MarqueeOncePerPass,
        };
    }

    /// <summary>The songs the queue's singers have waiting: the Singer Queue's ♫ figures added up.
    /// Songs of anyone not in the queue aren't counted. Read only when the message asks for it.</summary>
    private static async Task<int> CountSongsAsync(IServiceProvider? services, IReadOnlyList<KHostUser> queued)
    {
        if (queued.Count == 0 || services?.GetService<IPerformanceService>() is not { } performances)
            return 0;

        var singers = queued.Select(u => u.Id).ToHashSet();
        return (await performances.ReadQueuedAsync()).Count(p => singers.Contains(p.SingerId));
    }
}
