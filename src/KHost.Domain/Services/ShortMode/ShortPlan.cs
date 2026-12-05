namespace KHost.Domain.Services.ShortMode;

/// <summary>A song's short version: where its intro may start and which no-singing stretches can be
/// jumped, each with the host's on/off switch. One per song, kept in the cache (Beta: short mode).</summary>
/// <remarks>Every time is a song time in seconds at the written speed. The switches belong to the
/// song, not to one turn: everyone who sings it after a host turns a cut off gets it off too.
///
/// Worked out by <see cref="ShortModeRules"/> from the backing track and the timing's bars, and
/// worked out again by itself when <see cref="RulesVersion"/> or <see cref="AudioHash"/> no longer
/// match; see <c>ShortModePlans</c>.</remarks>
public sealed record ShortPlan
{
    /// <summary>The rules that made it. A plan from other rules is worked out again.</summary>
    public required int RulesVersion { get; init; }

    /// <summary>SHA-256 of the backing track it was worked out from, lower-case hex. A different
    /// track (a re-download that came back different) is worked out again.</summary>
    public required string AudioHash { get; init; }

    public DateTime CreatedUtc { get; init; }

    /// <summary>How long the song runs in full, as its timing states it.</summary>
    public required double DurationSeconds { get; init; }

    /// <summary>Where the short version starts instead of 0:00; null when the intro is already short.</summary>
    public ShortIntro? Intro { get; init; }

    /// <summary>The jumps, in song order.</summary>
    public IReadOnlyList<ShortCut> Cuts { get; init; } = [];

    /// <summary>Long no-singing stretches with no good jump, played in full. Shown, never switchable.</summary>
    public IReadOnlyList<ShortStretch> LeftInFull { get; init; } = [];

    /// <summary>Whether anything at all would make it shorter: an intro trim or a cut, on or off.</summary>
    public bool HasEdits => Intro is not null || Cuts.Count > 0;

    /// <summary>The kept pieces with the switches as they stand.</summary>
    public ShortTimeline Timeline() => ShortTimeline.Of(this);

    /// <summary>Every switch back on.</summary>
    public ShortPlan AllOn() => this with
    {
        Intro = Intro is { } intro ? intro with { On = true } : null,
        Cuts = [.. Cuts.Select(cut => cut with { On = true })],
    };
}

/// <summary>Start the song at <paramref name="StartAt"/> (a bar line four bars before the first
/// word), fading in over half a second.</summary>
public sealed record ShortIntro(double StartAt, bool On = true);

/// <summary>Jump from bar line <paramref name="From"/> to bar line <paramref name="To"/>, crossfading.</summary>
/// <param name="Match">How alike the music either side of the seam is, 0 to 1.</param>
/// <param name="LoudnessDb">Level after the seam against before it.</param>
public sealed record ShortCut(double From, double To, double Match, double LoudnessDb, bool On = true)
{
    public double Saves => To - From;
}

/// <summary>A stretch of song time.</summary>
public sealed record ShortStretch(double From, double To);
