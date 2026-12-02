using System.Globalization;
using KHost.Common.Chronography;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services;

/// <summary>When tonight began, by the host's own cut-off (App Settings → Tonight, 4:00 am unless
/// changed): what "tonight" means for tips, songs sung tonight and the first-time boost.</summary>
/// <remarks>Domain, not Abstractions: the cut-off is this machine's setting. The rule itself is
/// <see cref="ShowNight"/>.</remarks>
public interface IShowNightClock
{
    /// <summary>When the current night began, in UTC.</summary>
    DateTime TonightStartedAtUtc();

    /// <summary>Whether <paramref name="utc"/> falls in the current night: at or after its start and
    /// before its end.</summary>
    bool IsTonight(DateTime utc);
}

/// <inheritdoc />
/// <remarks>Reads the setting and the clock on every call, so a save applies at once and a night
/// ends while KHost runs.</remarks>
public sealed class ShowNightClock : IShowNightClock
{
    public sealed class ServiceOptions
    {
        public const string SectionName = "Show";

        /// <summary>The local time of day the night ends and the next begins, as <c>HH:mm</c>.</summary>
        /// <remarks>Text rather than a <see cref="TimeOnly"/>: a hand-edited value that names no time
        /// reads as the default instead of failing the bind.</remarks>
        public string? NightEndsAt { get; set; }
    }

    private readonly IOptionsMonitor<ServiceOptions> _options;
    private readonly TimeProvider _time;

    public ShowNightClock(IOptionsMonitor<ServiceOptions> options, TimeProvider time)
    {
        _options = options;
        _time = time;
    }

    private TimeOnly NightEndsAt => ReadNightEndsAt(_options.CurrentValue.NightEndsAt);

    /// <summary>The cut-off as configured; <see cref="ShowNight.DefaultEndsAt"/> when unset or unreadable.</summary>
    public static TimeOnly ReadNightEndsAt(string? configured)
        => TimeOnly.TryParse(configured, CultureInfo.InvariantCulture, out var endsAt) ? endsAt : ShowNight.DefaultEndsAt;

    /// <summary>How a cut-off is written to configuration, read back by <see cref="ReadNightEndsAt"/>.</summary>
    public static string WriteNightEndsAt(TimeOnly endsAt) => endsAt.ToString("HH:mm", CultureInfo.InvariantCulture);

    public DateTime TonightStartedAtUtc()
        => ShowNight.StartUtc(_time.GetUtcNow().UtcDateTime, NightEndsAt, _time.LocalTimeZone);

    public bool IsTonight(DateTime utc)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var endsAt = NightEndsAt;

        return utc >= ShowNight.StartUtc(now, endsAt, _time.LocalTimeZone)
            && utc < ShowNight.EndUtc(now, endsAt, _time.LocalTimeZone);
    }
}
