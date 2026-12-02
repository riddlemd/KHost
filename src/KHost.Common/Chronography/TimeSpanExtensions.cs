using System;
using System.Collections.Generic;
using System.Text;

namespace KHost.Common.Chronography
{
    /// <summary>Formatting a duration the way the console shows it, rather than a raw <see cref="TimeSpan"/>.</summary>
    public static class TimeSpanExtensions
    {
        /// <summary>Formats as "MM:SS", total minutes rather than rolling over into hours.</summary>
        public static string ToTotalMinutesAndSeconds(this TimeSpan value)
            => $"{(int)Math.Floor(value.TotalMinutes):D2}:{value.Seconds:D2}";

        /// <summary>Formats as "M:SS", the minutes unpadded, as a playhead or a running clock reads;
        /// total minutes, as <see cref="ToTotalMinutesAndSeconds"/>.</summary>
        public static string ToShortMinutesAndSeconds(this TimeSpan value)
            => $"{(int)Math.Floor(value.TotalMinutes)}:{value.Seconds:D2}";
    }
}
