using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;

namespace KHost.Domain.Services.BreakMusic;

/// <summary>The selected venue's break music fade, for providers that read it as a plain property.</summary>
/// <remarks>Kept here, read at start and again whenever the venue (or tonight's host) changes or is
/// saved, because the contract's property is synchronous. Not folded into
/// <see cref="BreakMusicService"/>: that service is built from every provider, so a provider asking
/// for it in its constructor would close a cycle.</remarks>
public sealed class BreakMusicSettings : IBreakMusicSettings, IDisposable
{
    private readonly IVenuesService _venues;
    private readonly IDisposable _subscription;

    // Ticks, swapped whole: read by providers on any thread.
    private long _fadeTicks = BreakMusicFade.Of(null).Ticks;

    public BreakMusicSettings(IVenuesService venues, IMessageBroker broker)
    {
        _venues = venues;
        _subscription = broker.Subscribe<SelectedVenueChanged>((_, _) => ReadAsync());
        _ = ReadAsync();
    }

    public TimeSpan FadeDuration => TimeSpan.FromTicks(Interlocked.Read(ref _fadeTicks));

    /// <summary>Reads the selected venue's fade again; the one kept stays if it cannot be read.</summary>
    public async Task ReadAsync()
    {
        try
        {
            var settings = (await _venues.ReadSelectedVenueAsync())?.Settings;
            Interlocked.Exchange(ref _fadeTicks, BreakMusicFade.Of(settings).Ticks);
        }
        catch (Exception)
        {
            // Never fatal: the bed fades as it last did.
        }
    }

    public void Dispose() => _subscription.Dispose();
}
