using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>Every component's source, and the one rule the host applies to all of them.</summary>
internal static class ScreenComponentSources
{
    /// <summary>One source per component, in <see cref="ScreenLayouts.Items"/> order. New instances
    /// each call: a source may hold a cache (the QR code's encodes) for the provider that owns it.</summary>
    internal static IReadOnlyList<IScreenComponentSource> Create() =>
    [
        new MarqueeSource(),
        new LyricProgressSource(),
        new GuestQrCodeSource(),
        new SongTitleSource(),
        new SingerNameSource(),
        new UpNextSource(),
        new BreakMusicCardSource(),
        new VenueLogoSource(),
        new HostLogoSource(),
    ];

    /// <summary>The source's content, or null for a component the layout leaves off (a draft
    /// included): the screen gives it no room, so nothing is read for it.</summary>
    /// <remarks>The only gate the host keeps. Moments are the screen's: it knows the song clock, so a
    /// component placed at any moment always gets its content.</remarks>
    internal static async Task<ScreenComponentContent?> ReadPlacedAsync(
        this IScreenComponentSource source, ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        var placed = context.Layout.Items.FirstOrDefault(entry => entry.Item == source.Item);
        if (placed is null || placed.Slot == ScreenSlot.Off) return null;

        return await source.ReadAsync(context, cancellationToken);
    }

    /// <summary>Trimmed, or null for nothing worth drawing.</summary>
    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
