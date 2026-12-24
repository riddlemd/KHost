using System.Globalization;
using System.Text;
using KHost.DataAccess.Models;

namespace KHost.Domain.Services.NightLog;

/// <summary>A night's events as CSV, for a spreadsheet.</summary>
/// <remarks>Built and tested, but not offered in the console yet: export is kept for the paid tier
/// (<c>NightLogDialog.AllowExport</c>).</remarks>
public static class NightLogCsv
{
    public static readonly string[] Header =
    [
        "Time", "Category", "Event", "Singer", "Song", "Artist",
        "Played (s)", "Song length (s)", "Waited (s)", "Tip", "Detail",
    ];

    /// <param name="zone">The time zone times are written in (the venue's machine).</param>
    public static string Build(IEnumerable<NightEvent> events, TimeZoneInfo zone)
    {
        var csv = new StringBuilder();
        AppendRow(csv, Header);

        foreach (var e in events.OrderBy(e => e.OccurredAt))
        {
            var line = NightLogText.Describe(e);
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.OccurredAt, DateTimeKind.Utc), zone);

            AppendRow(csv,
            [
                local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                NightLogText.LabelOf(NightLogText.CategoryOf(e.Kind)),
                line.Text,
                e.SingerName,
                e.SongTitle,
                e.SongArtist,
                Number(e.PlayedSeconds),
                Number(e.SongSeconds),
                Number(e.WaitSeconds),
                e.AmountInCents is { } cents ? (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture) : null,
                line.Detail,
            ]);
        }

        return csv.ToString();
    }

    /// <summary>A file name for the night that began at <paramref name="nightStartedLocal"/>.</summary>
    public static string FileName(DateTime nightStartedLocal)
        => $"night-log-{nightStartedLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv";

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static void AppendRow(StringBuilder csv, IReadOnlyList<string?> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0) csv.Append(',');
            csv.Append(Cell(cells[i]));
        }

        csv.Append("\r\n");
    }

    /// <summary>Quoted when it holds a comma, quote or line break (RFC 4180). A cell a spreadsheet
    /// would run as a formula (a singer named "=HYPERLINK(...)") gets a leading apostrophe.</summary>
    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;

        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
