using System.Globalization;

namespace KHost.UserInterface.Models;

/// <summary>A file or download size as the console writes it: the largest whole unit, one decimal at most
/// ("512 B", "36 KB", "2.8 MB"), so every place that shows a size reads the same.</summary>
internal static class ByteSizeText
{
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString(unit == 0 ? "0" : "0.#", CultureInfo.CurrentCulture)} {units[unit]}";
    }
}
