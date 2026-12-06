using KHost.Common.Chronography;

namespace KHost.UserInterface.Models;

/// <summary>How the console writes a short version's times (Beta: short mode).</summary>
public static class ShortVersionDisplay
{
    /// <summary>Song seconds as m:ss, the way Now Playing writes times ("1:53"); never before 0:00.</summary>
    public static string Time(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToShortMinutesAndSeconds();
}
