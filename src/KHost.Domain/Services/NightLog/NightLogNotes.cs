using System.Globalization;
using KHost.Abstractions.Models;

namespace KHost.Domain.Services.NightLog;

/// <summary>The detail lines recorded with a song, worked out where the song is in hand.</summary>
public static class NightLogNotes
{
    /// <summary>For a song added: who asked, the name it was asked under, its key and speed, and the
    /// singer's note (a dedication).</summary>
    /// <param name="askedAs">The name the caller asked for (a remote nickname), before KHost filled in
    /// the singer's own; null when none was asked for.</param>
    public static string? ForQueued(Performance performance, string? askedAs, EnqueueOrigin origin)
        => Join(
            origin == EnqueueOrigin.Remote ? "remote sign-up" : null,
            string.IsNullOrWhiteSpace(askedAs) ? null : $"as “{askedAs.Trim()}”",
            KeyAndSpeed(performance.Pitch, performance.Tempo),
            Quoted(performance.SingerNotes));

    /// <summary>For a song sung or stopped: its key and speed, the name sung under when it differs
    /// from the singer's own, and the singer's note.</summary>
    public static string? ForSung(Performance performance, string? singerName)
        => Join(
            KeyAndSpeed(performance.Pitch, performance.Tempo),
            !string.IsNullOrWhiteSpace(performance.SungAs) && !string.Equals(performance.SungAs.Trim(), singerName?.Trim(), StringComparison.Ordinal)
                ? $"sung as “{performance.SungAs.Trim()}”"
                : null,
            Quoted(performance.SingerNotes));

    /// <summary>"key −2 · speed +5%", or null for a song as recorded.</summary>
    public static string? KeyAndSpeed(int pitch, int tempo)
        => Join(
            pitch == 0 ? null : "key " + pitch.ToString("+#;−#;0", CultureInfo.InvariantCulture),
            tempo == 0 ? null : "speed " + tempo.ToString("+#;−#;0", CultureInfo.InvariantCulture) + "%");

    private static string? Quoted(string? text) => string.IsNullOrWhiteSpace(text) ? null : $"“{text.Trim()}”";

    private static string? Join(params string?[] parts)
    {
        var shown = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

        return shown.Count == 0 ? null : string.Join(" · ", shown);
    }
}
