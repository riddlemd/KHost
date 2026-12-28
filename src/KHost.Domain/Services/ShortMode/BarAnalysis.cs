namespace KHost.Domain.Services.ShortMode;

/// <summary>One bar of the backing track, described for matching: its chords, its loudness and the
/// shape of its rhythm.</summary>
/// <param name="Chroma">Energy per pitch class (C to B), scaled to length one.</param>
/// <param name="Rms">The bar's level, as a plain RMS of its samples.</param>
/// <param name="Rhythm">Where in the bar the hits land: onset strength squeezed to
/// <see cref="BarAnalysis.RhythmSteps"/> steps, scaled to length one.</param>
public sealed record BarFeatures(double[] Chroma, double Rms, double[] Rhythm);

/// <summary>Describes each bar of a decoded backing track for <see cref="ShortModeRules"/>.</summary>
/// <remarks>Ported step for step from the reference the rules were approved by ear with
/// (<c>mockups/short-mode/ref_v1.py</c>): mono at 22050 Hz, a 4096-point periodic Hann window every
/// 512 samples centered on its hop (zero padded at the ends), chroma from the bins between 55 Hz and
/// 5 kHz, rhythm as the positive change in log-magnitude from one window to the next.</remarks>
public static class BarAnalysis
{
    public const int SampleRate = 22050;
    public const int WindowSize = 4096;
    public const int Hop = 512;
    public const int RhythmSteps = 16;

    /// <summary>One entry per bar: bar <c>i</c> runs from <paramref name="bars"/>[i] to [i + 1], so
    /// there is one fewer than there are bar lines.</summary>
    /// <param name="samples">The backing track, mono at <see cref="SampleRate"/>.</param>
    public static IReadOnlyList<BarFeatures> Of(float[] samples, IReadOnlyList<double> bars)
    {
        if (bars.Count < 2) return [];

        var (chroma, flux) = Frames(samples);
        var frameCount = flux.Length;
        var result = new List<BarFeatures>(bars.Count - 1);

        for (var bar = 0; bar < bars.Count - 1; bar++)
        {
            var a = (int)Math.Round(bars[bar] * SampleRate / Hop);
            var b = Math.Max((int)Math.Round(bars[bar + 1] * SampleRate / Hop), a + 1);
            a = Math.Min(a, frameCount - 1);
            b = Math.Min(b, frameCount);

            var barChroma = new double[12];
            for (var t = a; t < b; t++)
                for (var c = 0; c < 12; c++) barChroma[c] += chroma[t, c];
            for (var c = 0; c < 12; c++) barChroma[c] /= Math.Max(1, b - a);

            result.Add(new BarFeatures(Normalized(barChroma), Rms(samples, bars[bar], bars[bar + 1]), Normalized(Squeeze(flux, a, b))));
        }

        return result;
    }

    /// <summary>Chroma and onset strength for every window.</summary>
    private static (double[,] Chroma, double[] Flux) Frames(float[] samples)
    {
        var half = WindowSize / 2;
        var count = 1 + samples.Length / Hop;

        var chroma = new double[count, 12];
        var flux = new double[count];

        var real = new double[WindowSize];
        var imaginary = new double[WindowSize];
        var previous = new double[half + 1];
        var current = new double[half + 1];

        for (var t = 0; t < count; t++)
        {
            // Window t is centered on sample t * Hop, with silence beyond either end.
            var first = t * Hop - half;
            for (var n = 0; n < WindowSize; n++)
            {
                var at = first + n;
                real[n] = at >= 0 && at < samples.Length ? samples[at] * Window[n] : 0;
                imaginary[n] = 0;
            }

            RadixTwoFft.Transform(real, imaginary);

            var change = 0.0;
            for (var k = 0; k <= half; k++)
            {
                var power = real[k] * real[k] + imaginary[k] * imaginary[k];
                if (PitchClass[k] >= 0) chroma[t, PitchClass[k]] += power;

                current[k] = Math.Log(1 + Math.Sqrt(power));
                if (t > 0) change += Math.Max(0, current[k] - previous[k]);
            }

            flux[t] = change;
            (previous, current) = (current, previous);
        }

        return (chroma, flux);
    }

    /// <summary>Periodic Hann: the shape numpy's <c>hanning(N + 1)[:-1]</c> gives.</summary>
    private static readonly double[] Window = [.. Enumerable.Range(0, WindowSize)
        .Select(n => 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / WindowSize))];

    /// <summary>Each FFT bin's pitch class (C = 0), or -1 outside 55 Hz to 5 kHz. Rounded to even, as
    /// numpy rounds.</summary>
    private static readonly int[] PitchClass = [.. Enumerable.Range(0, WindowSize / 2 + 1).Select(bin =>
    {
        var hertz = (double)bin * SampleRate / WindowSize;
        if (hertz < 55 || hertz > 5000) return -1;

        var note = (int)Math.Round(12 * Math.Log2(hertz / 440), MidpointRounding.ToEven) + 69;
        return ((note % 12) + 12) % 12;
    })];

    /// <summary>Onset strength over windows [a, b) resampled to <see cref="RhythmSteps"/> points,
    /// linearly, end to end.</summary>
    private static double[] Squeeze(double[] flux, int a, int b)
    {
        var steps = new double[RhythmSteps];
        var length = b - a;
        if (length <= 1) return steps;

        for (var i = 0; i < RhythmSteps; i++)
        {
            var x = (double)i * (length - 1) / (RhythmSteps - 1);
            var low = (int)Math.Floor(x);
            var high = Math.Min(low + 1, length - 1);
            steps[i] = flux[a + low] + (flux[a + high] - flux[a + low]) * (x - low);
        }

        return steps;
    }

    private static double Rms(float[] samples, double from, double to)
    {
        int a = (int)(from * SampleRate), b = Math.Min((int)(to * SampleRate), samples.Length);
        if (b <= a) return 0;

        double sum = 0;
        for (var n = a; n < b; n++) sum += (double)samples[n] * samples[n];
        return Math.Sqrt(sum / (b - a));
    }

    private static double[] Normalized(double[] values)
    {
        var length = Math.Sqrt(values.Sum(v => v * v)) + 1e-9;
        return [.. values.Select(v => v / length)];
    }
}
