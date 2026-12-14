using System.Globalization;
using KHost.Abstractions.Models;

namespace KHost.Domain.Services;

/// <summary>Gives the words a song's timing leaves uncolored the venue's colors.</summary>
/// <remarks>Applied to the timing itself, ahead of every other adjustment, so the screen, the
/// burn-in and the color-blind adjustment all see the venue's color rather than each falling
/// back to its own. A color the timing names is kept.</remarks>
public static class VenueLyricColors
{
    /// <summary>The lyrics with every unset sung, unsung and count-in edge color filled in, or
    /// <paramref name="lyrics"/> itself when nothing was unset that the venue colors.</summary>
    public static TimedLyrics FillUnset(TimedLyrics lyrics, LyricColor? sung, LyricColor? unsung, LyricColor? outline)
    {
        var changed = false;

        var pages = lyrics.Pages.Select(page =>
        {
            if ((page.Active is not null || sung is null) && (page.Inactive is not null || unsung is null)) return page;
            changed = true;
            return page with { Active = page.Active ?? sung, Inactive = page.Inactive ?? unsung };
        }).ToList();

        var countIns = lyrics.CountIns.Select(countIn =>
        {
            if ((countIn.Active is not null || sung is null) && (countIn.Inactive is not null || unsung is null)
                && (countIn.Border is not null || outline is null)) return countIn;
            changed = true;
            return countIn with { Active = countIn.Active ?? sung, Inactive = countIn.Inactive ?? unsung, Border = countIn.Border ?? outline };
        }).ToList();

        return changed ? lyrics with { Pages = pages, CountIns = countIns } : lyrics;
    }

    /// <summary><c>#rrggbb</c> as a lyric color; null for null or anything else.</summary>
    public static LyricColor? FromHex(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#'
            || !int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return null;

        return new LyricColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}
