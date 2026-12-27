namespace KHost.UserInterface.Models;

/// <summary>Writes how long ago a singer last sang (the selected singer's header): always the time
/// since, never a clock time or a date.</summary>
public static class LastSangDisplay
{
    /// <summary>"just now", "45m ago", "1h 20m ago", "15d ago", "2mo ago", "1y ago".</summary>
    public static string Format(TimeSpan ago)
    {
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes}m ago";
        if (ago < TimeSpan.FromDays(1)) return ago.Minutes == 0 ? $"{(int)ago.TotalHours}h ago" : $"{(int)ago.TotalHours}h {ago.Minutes}m ago";
        if (ago < TimeSpan.FromDays(60)) return $"{(int)ago.TotalDays}d ago";
        if (ago < TimeSpan.FromDays(365)) return $"{Months(ago)}mo ago";
        return $"{(int)(ago.TotalDays / 365)}y ago";
    }

    /// <summary>Whole months, by the average month; never under 2, since anything shorter reads in days.</summary>
    private static int Months(TimeSpan ago) => Math.Max(2, (int)(ago.TotalDays / 30.44));

    /// <summary>The hover text: the time in words, the venue when it was another night, and the song.</summary>
    public static string Describe(TimeSpan ago, string? song, string? artist, string? venue)
    {
        var text = "Last sang " + InWords(ago);
        if (!string.IsNullOrWhiteSpace(venue)) text += $", at {venue}";
        if (!string.IsNullOrWhiteSpace(song)) text += string.IsNullOrWhiteSpace(artist) ? $": {song}" : $": {song} ({artist})";
        return text;
    }

    private static string InWords(TimeSpan ago)
    {
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{Count((int)ago.TotalMinutes, "minute")} ago";
        if (ago < TimeSpan.FromDays(1))
            return ago.Minutes == 0
                ? $"{Count((int)ago.TotalHours, "hour")} ago"
                : $"{Count((int)ago.TotalHours, "hour")} {Count(ago.Minutes, "minute")} ago";
        if (ago < TimeSpan.FromDays(60)) return $"{Count((int)ago.TotalDays, "day")} ago";
        if (ago < TimeSpan.FromDays(365)) return $"{Count(Months(ago), "month")} ago";
        return $"{Count((int)(ago.TotalDays / 365), "year")} ago";
    }

    private static string Count(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}
