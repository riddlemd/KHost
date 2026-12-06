using KHost.Abstractions.Models;

namespace KHost.Domain.Services.ShortMode;

/// <summary>The pieces of a song a short version keeps, and the arithmetic between song time and
/// short time.</summary>
/// <remarks>Short time is what the room hears: zero where the short version starts, each kept piece
/// straight after the last. Everything the host shows or sends for a short song is short time — the
/// position, the length, the words — and only the stems and the plan are song time.</remarks>
public sealed class ShortTimeline
{
    /// <summary>The kept pieces of the song, in song time and order.</summary>
    public IReadOnlyList<ShortStretch> Pieces { get; }

    /// <summary>Where each piece starts in short time.</summary>
    private readonly double[] _starts;

    private ShortTimeline(IReadOnlyList<ShortStretch> pieces)
    {
        Pieces = pieces;
        _starts = new double[pieces.Count];
        for (var i = 1; i < pieces.Count; i++)
            _starts[i] = _starts[i - 1] + (pieces[i - 1].To - pieces[i - 1].From);
    }

    /// <summary>The kept pieces of <paramref name="plan"/> with only its switched-on edits.</summary>
    public static ShortTimeline Of(ShortPlan plan)
    {
        var pieces = new List<ShortStretch>();
        var from = plan.Intro is { On: true } intro ? intro.StartAt : 0;

        foreach (var cut in plan.Cuts.Where(cut => cut.On && cut.From >= from).OrderBy(cut => cut.From))
        {
            pieces.Add(new ShortStretch(from, cut.From));
            from = cut.To;
        }

        pieces.Add(new ShortStretch(from, Math.Max(from, plan.DurationSeconds)));

        return new ShortTimeline(pieces);
    }

    /// <summary>The whole song, nothing cut.</summary>
    public static ShortTimeline Full(double durationSeconds) => new([new ShortStretch(0, durationSeconds)]);

    /// <summary>True when nothing is cut: short time is song time.</summary>
    public bool IsFull => Pieces.Count == 1 && Pieces[0].From <= 0;

    /// <summary>How long the short version runs.</summary>
    public double Length => _starts[^1] + (Pieces[^1].To - Pieces[^1].From);

    /// <summary><see cref="Length"/>, for a song's played length.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(Length);

    /// <summary>Where song time <paramref name="songSeconds"/> sits in short time. Inside a cut (or
    /// before a trimmed intro) it is the seam the cut became; past the end it runs on.</summary>
    public double ToShort(double songSeconds)
    {
        for (var i = 0; i < Pieces.Count; i++)
        {
            // Before this piece: in the cut (or trimmed intro) ahead of it, which is its seam.
            if (songSeconds < Pieces[i].From) return _starts[i];
            if (songSeconds <= Pieces[i].To || i == Pieces.Count - 1) return _starts[i] + (songSeconds - Pieces[i].From);
        }

        return songSeconds;
    }

    /// <summary>Which song time plays at short time <paramref name="shortSeconds"/>.</summary>
    public double ToSong(double shortSeconds)
    {
        if (shortSeconds <= 0) return Pieces[0].From;

        // The last piece whose start is at or before it: a seam reads as the landing, not the cut.
        var i = Pieces.Count - 1;
        while (i > 0 && _starts[i] > shortSeconds) i--;

        return Pieces[i].From + (shortSeconds - _starts[i]);
    }

    /// <summary>The words moved onto short time, the length shortened, and bars inside a cut dropped.</summary>
    /// <remarks>Cuts sit where nobody sings, so no syllable is lost: a page or count-in that straddles
    /// a cut only gets shorter. A count-in left with no length is dropped.</remarks>
    public TimedLyrics Remap(TimedLyrics lyrics)
    {
        if (IsFull) return lyrics;

        return lyrics with
        {
            DurationSeconds = Length,
            Pages = [.. lyrics.Pages.Select(page => page with
            {
                ShowFromSeconds = ToShort(page.ShowFromSeconds),
                ShowUntilSeconds = ToShort(page.ShowUntilSeconds),
                Lines = [.. page.Lines.Select(line => line with
                {
                    Syllables = [.. line.Syllables.Select(syllable => syllable with
                    {
                        StartSeconds = ToShort(syllable.StartSeconds),
                        EndSeconds = ToShort(syllable.EndSeconds),
                    })],
                    LeadIn = line.LeadIn is { } leadIn ? leadIn with { StartSeconds = ToShort(leadIn.StartSeconds) } : null,
                })],
            })],
            CountIns = [.. lyrics.CountIns
                .Select(countIn => countIn with { StartSeconds = ToShort(countIn.StartSeconds), EndSeconds = ToShort(countIn.EndSeconds) })
                .Where(countIn => countIn.EndSeconds > countIn.StartSeconds)],
            Bars = [.. lyrics.Bars.Where(IsPlayed).Select(ToShort).Distinct()],
        };
    }

    /// <summary>Whether song time <paramref name="songSeconds"/> is heard: inside a kept piece.</summary>
    public bool IsPlayed(double songSeconds)
        => Pieces.Any(piece => songSeconds >= piece.From && songSeconds <= piece.To)
           || songSeconds > Pieces[^1].To;
}
