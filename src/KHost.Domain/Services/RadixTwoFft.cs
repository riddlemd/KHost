namespace KHost.Domain.Services;

/// <summary>The FFT the host's own audio readers share: the visualiser's levels and the short
/// version's bar matching.</summary>
internal static class RadixTwoFft
{
    /// <summary>In-place radix-2 FFT; the length must be a power of two.</summary>
    public static void Transform(double[] real, double[] imaginary)
    {
        var length = real.Length;

        for (int i = 1, j = 0; i < length; i++)
        {
            var bit = length >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;

            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }

        for (var size = 2; size <= length; size <<= 1)
        {
            var angle = -2 * Math.PI / size;
            double stepReal = Math.Cos(angle), stepImaginary = Math.Sin(angle);

            for (var start = 0; start < length; start += size)
            {
                double wReal = 1, wImaginary = 0;

                for (var k = 0; k < size / 2; k++)
                {
                    int even = start + k, odd = even + size / 2;
                    var tReal = real[odd] * wReal - imaginary[odd] * wImaginary;
                    var tImaginary = real[odd] * wImaginary + imaginary[odd] * wReal;

                    real[odd] = real[even] - tReal;
                    imaginary[odd] = imaginary[even] - tImaginary;
                    real[even] += tReal;
                    imaginary[even] += tImaginary;

                    (wReal, wImaginary) = (wReal * stepReal - wImaginary * stepImaginary, wReal * stepImaginary + wImaginary * stepReal);
                }
            }
        }
    }
}
