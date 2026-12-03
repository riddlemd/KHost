using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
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

    /// <summary>Who is next, however the queue, the turns or the mic moved it; and the queue itself,
    /// since the message's <c>{singers-count}</c> counts it and a singer joining at the back moves no one who is next.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed)
    {
        var upNext = broker.Subscribe<UpNextChanged>(_ => changed());
        var queue = broker.Subscribe<SingerQueueChanged>(_ => changed());
        return new Both(upNext, queue);
    }

    private sealed class Both(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            first.Dispose();
            second.Dispose();
        }
    }

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (context.Venue?.Settings is not { } settings
            || context.Services?.GetService<IUpNextService>() is not { } upNext)
            return null;

        var upcoming = await upNext.ReadAsync(settings.MarqueeSingerCount, cancellationToken);
        // The Singer Queue's own count, as its header badge shows it.
        var singers = context.Services?.GetService<ISingerQueueService>()?.Users.Count ?? 0;
        var glyph = MarqueeEntrySegmenter.ResolveGlyph(settings.MarqueeDividerShape);
        var colours = settings.ResolveScreenColours();

        var segments = new List<MarqueeSegment>();
        foreach (var (entry, index) in upcoming.Select((entry, index) => (entry, index)))
        {
            // Glyph null means "None" was chosen: entries run together with no divider at all.
            if (index > 0 && glyph is not null)
                segments.Add(new MarqueeSegment { Text = "", Kind = MarqueeSegmentKind.Separator });

            segments.AddRange(MarqueeEntrySegmenter.ComposeSegments(entry, settings.MarqueeEntryFormat));
        }

        return new MarqueeContent
        {
            Entries = segments,
            Message = MarqueeText.ComposeMessage(settings.MarqueeMessage, singers),

            BackgroundColor = colours.MarqueeBackground,
            TextColor = colours.MarqueeText,
            SingerColor = colours.MarqueeSinger,
            SongColor = colours.MarqueeSong,
            DividerColor = colours.MarqueeDivider,
            DividerGlyph = glyph,
            BackgroundOpacityPercent = settings.MarqueeBackgroundOpacity,
            FontSizePixels = settings.MarqueeFontSizePixels,
            ScrollSpeed = settings.MarqueeScrollSpeed,
            PinLabel = settings.MarqueePinLabel,
        };
    }
}
