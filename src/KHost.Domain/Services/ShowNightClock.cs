using System.Globalization;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Chronography;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>When tonight began, by the selected venue's own cut-off (Edit Venue → General → Night
/// ends at, 4:00 am unless changed): what "tonight" means for tips, songs sung tonight and the
/// first-time boost.</summary>
/// <remarks>The rule itself is <see cref="ShowNight"/>.</remarks>
public interface IShowNightClock
{
    /// <summary>When the current night began, in UTC.</summary>
    DateTime TonightStartedAtUtc();

    /// <summary>Whether <paramref name="utc"/> falls in the current night: at or after its start and
    /// before its end.</summary>
    bool IsTonight(DateTime utc);
}

/// <inheritdoc />
/// <remarks>Reads the clock on every call, so a night ends while KHost runs. The cut-off is kept
/// from the selected venue as last read (<see cref="Venue.VenueSettings.NightEndsAt"/>): the answers
/// here are asked for where nothing can wait on the database. It is read again on every
/// <see cref="SelectedVenueChanged"/>, so another venue selected, or the selected one saved, counts at
/// once; <see cref="RefreshAsync"/> reads it at startup, once the venue is restored.</remarks>
public sealed class ShowNightClock : IShowNightClock, IDisposable
{
    private readonly TimeProvider _time;
    private readonly IVenuesService? _venues;
    private readonly ILogger<ShowNightClock>? _logger;
    private readonly IDisposable? _subscription;

    // Minutes from midnight: one word, so a reader never sees half of a change.
    private volatile int _endsAtMinutes = MinutesOf(ShowNight.DefaultEndsAt);

    /// <param name="venues">Left out, the cut-off stays 4:00 am.</param>
    public ShowNightClock(
        TimeProvider time, IVenuesService? venues = null, IMessageBroker? broker = null, ILogger<ShowNightClock>? logger = null)
    {
        _time = time;
        _venues = venues;
        _logger = logger;
        _subscription = broker?.Subscribe<SelectedVenueChanged>((_, _) => RefreshAsync());
    }

    private TimeOnly NightEndsAt => TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(_endsAtMinutes));

    /// <summary>Takes the cut-off from the selected venue as stored now; 4:00 am when none is selected
    /// or it names none.</summary>
    /// <remarks>Never throws: a venue that cannot be read keeps the cut-off already held.</remarks>
    public async Task RefreshAsync()
    {
        if (_venues is null) return;

        try
        {
            var venue = await _venues.ReadSelectedVenueAsync();
            _endsAtMinutes = MinutesOf(venue?.Settings.NightEndsAt ?? ShowNight.DefaultEndsAt);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Counting tonight from {NightEndsAt} still: the selected venue could not be read", NightEndsAt);
        }
    }

    private static int MinutesOf(TimeOnly time) => time.Hour * 60 + time.Minute;

    /// <summary>A cut-off as App Settings kept it before it moved to the venue (<c>HH:mm</c>);
    /// <see cref="ShowNight.DefaultEndsAt"/> when unset or unreadable.</summary>
    public static TimeOnly ReadNightEndsAt(string? configured)
        => TimeOnly.TryParse(configured, CultureInfo.InvariantCulture, out var endsAt) ? endsAt : ShowNight.DefaultEndsAt;

    public DateTime TonightStartedAtUtc()
        => ShowNight.StartUtc(_time.GetUtcNow().UtcDateTime, NightEndsAt, _time.LocalTimeZone);

    public bool IsTonight(DateTime utc)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var endsAt = NightEndsAt;

        return utc >= ShowNight.StartUtc(now, endsAt, _time.LocalTimeZone)
            && utc < ShowNight.EndUtc(now, endsAt, _time.LocalTimeZone);
    }

    public void Dispose() => _subscription?.Dispose();
}
