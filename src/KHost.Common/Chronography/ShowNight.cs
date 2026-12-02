namespace KHost.Common.Chronography;

/// <summary>A show night: from one local cut-off (4:00 am unless the host changes it) to the next,
/// so a show running past midnight stays one night.</summary>
/// <remarks>Instants are UTC. The cut-off is a local time of day, and each night starts the first
/// moment the local clock reads it: where clocks skip it (spring forward), the night ends at the
/// jump; where they pass it twice (fall back), at the first pass.</remarks>
public static class ShowNight
{
    /// <summary>The cut-off when the host has set none.</summary>
    public static readonly TimeOnly DefaultEndsAt = new(4, 0);

    /// <summary>When the night <paramref name="nowUtc"/> falls in began, in UTC: the most recent
    /// local cut-off at or before it.</summary>
    /// <remarks>Before the cut-off belongs to the previous evening's night.</remarks>
    public static DateTime StartUtc(DateTime nowUtc, TimeOnly endsAt, TimeZoneInfo timeZone)
    {
        var now = AsUtc(nowUtc);
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, timeZone).Date;

        var cutOff = CutOffUtc(today, endsAt, timeZone);
        return cutOff <= now ? cutOff : CutOffUtc(today.AddDays(-1), endsAt, timeZone);
    }

    /// <summary>When the night <paramref name="nowUtc"/> falls in ends, in UTC: the first local
    /// cut-off after it, which is also when the next night starts.</summary>
    public static DateTime EndUtc(DateTime nowUtc, TimeOnly endsAt, TimeZoneInfo timeZone)
    {
        var now = AsUtc(nowUtc);
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, timeZone).Date;

        var cutOff = CutOffUtc(today, endsAt, timeZone);
        return cutOff > now ? cutOff : CutOffUtc(today.AddDays(1), endsAt, timeZone);
    }

    /// <summary>The first instant on <paramref name="localDate"/> the local clock reads
    /// <paramref name="endsAt"/> or later.</summary>
    private static DateTime CutOffUtc(DateTime localDate, TimeOnly endsAt, TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(localDate.Date + endsAt.ToTimeSpan(), DateTimeKind.Unspecified);

        // Passed twice: the first pass is the one with the larger offset (still on summer time).
        if (timeZone.IsAmbiguousTime(local))
            return DateTime.SpecifyKind(local - timeZone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);

        // Skipped: the clock jumps from before it to the first minute after the gap, and that jump
        // is the first moment it reads the cut-off or later. A gap lasts minutes, not days.
        while (timeZone.IsInvalidTime(local))
            local = local.AddMinutes(1).AddTicks(-(local.Ticks % TimeSpan.TicksPerMinute));

        return TimeZoneInfo.ConvertTimeToUtc(local, timeZone);
    }

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        // Stored times come back from SQLite unmarked; every one of them is UTC.
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
