using System.Globalization;

namespace KHost.Domain.Services;

/// <summary>Reads and settles the HLS playlist an encode writes into its session directory.</summary>
internal static class HlsPlaylistFile
{
    internal const string FileName = "stream.m3u8";

    private const string EndList = "#EXT-X-ENDLIST";

    /// <summary>Adds the end marker to a playlist ffmpeg left open; true when it was added.</summary>
    /// <remarks>Saved whole (<see cref="WholeFiles"/>) rather than appended to, so a display never reads
    /// half a line; the read and the replace wait out a scanner holding the file a moment on Windows.</remarks>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not wait.</param>
    internal static async Task<bool> EndPlaylistAsync(string directory, Func<TimeSpan, Task>? wait = null)
    {
        var playlist = Path.Combine(directory, FileName);

        var text = await BriefFileHolds.RetryAsync(() => File.ReadAllTextAsync(playlist), wait);
        if (text.Contains(EndList, StringComparison.Ordinal)) return false;

        await WholeFiles.SaveTextAsync(playlist, (text.EndsWith('\n') ? text : text + "\n") + EndList + "\n", wait: wait);
        return true;
    }

    /// <summary>The duration of each segment a playlist lists, in order; -1 for one it cannot read.</summary>
    internal static List<double> ListedSegmentSeconds(string playlist) =>
    [
        .. playlist.Split('\n')
            .Where(line => line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            .Select(line => double.TryParse(
                line["#EXTINF:".Length..].TrimEnd(',', '\r'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? d
                : -1)
    ];

    /// <summary>Moves a playlist .tmp ffmpeg left behind over the playlist; true when one was moved.</summary>
    /// <remarks>Retried over a brief hold on Windows, as whatever blocked ffmpeg's rename may still hold
    /// the file for a moment.</remarks>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not wait.</param>
    internal static async Task<bool> CompletePlaylistAsync(string directory, Func<TimeSpan, Task>? wait = null)
    {
        var playlist = Path.Combine(directory, FileName);
        var pending = playlist + ".tmp";

        if (!File.Exists(pending)) return false;

        try
        {
            await WholeFiles.ReplaceAsync(pending, playlist, wait);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false; // Gone since it was looked for: nothing left to move.
        }
    }
}
